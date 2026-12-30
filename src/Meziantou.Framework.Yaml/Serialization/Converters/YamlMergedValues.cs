namespace Meziantou.Framework.Yaml.Serialization.Converters;

/// <summary>
/// Finds whether the values of a mapping can be shared by the dictionaries that merge it: they must be immutable, and only
/// depend on the nodes of the mapping. The other values are read again for each dictionary.
/// </summary>
internal static class YamlMergedValues
{
    /// <summary>Determines whether a converter reads values that can be shared, when <see cref="AreImmutable"/> accepts them.</summary>
    public static bool CanShare(YamlReader reader, YamlConverter? valueConverter) => valueConverter switch
    {
        YamlStringConverter or YamlBooleanConverter or YamlCharConverter => true,
        YamlSByteConverter or YamlByteConverter or YamlInt16Converter or YamlUInt16Converter => true,
        YamlInt32Converter or YamlUInt32Converter or YamlInt64Converter or YamlUInt64Converter => true,
        YamlSingleConverter or YamlDoubleConverter or YamlDecimalConverter => true,

        // A tag can create an instance of any type, with any converter
        YamlUntypedObjectConverter => !reader.Options.UnsafeAllowDeserializeFromTagTypeName,
        _ => false,
    };

    /// <summary>Determines whether the generated code reads values that can be shared, when <see cref="AreImmutable"/> accepts them.</summary>
    public static bool CanShareGenerated<TDictionary, TValue>(YamlReader reader)
    {
        if (typeof(TValue) == typeof(object))
        {
            if (!CanShare(reader, reader.GetConverter(typeof(object))))
                return false;
        }
        else if (typeof(TValue) != typeof(string) && !(typeof(TValue).IsPrimitive && !typeof(TValue).IsEnum) && typeof(TValue) != typeof(decimal))
        {
            return false;
        }

        // The generated code uses the custom converters of the options
        return reader.Options.Converters.Count == 0 ||
               (!reader.TryGetCustomConverter(typeof(TValue), out _) && !reader.TryGetCustomConverter(typeof(TDictionary), out _));
    }

    /// <summary>Determines whether the values that were read are immutable: an untyped value can be a list or a dictionary.</summary>
    public static bool AreImmutable<TKey, TValue>(IEnumerable<KeyValuePair<TKey, TValue>> entries)
        where TKey : notnull
    {
        if (typeof(TValue) != typeof(object))
            return true;

        // The dictionaries are enumerated without the calls of the interfaces
        if (entries is Dictionary<TKey, TValue> dictionary)
        {
            foreach (var entry in dictionary)
            {
                if (entry.Value is not (null or string or ValueType))
                    return false;
            }

            return true;
        }

        foreach (var entry in entries)
        {
            if (entry.Value is not (null or string or ValueType))
                return false;
        }

        return true;
    }
}
