using System.Reflection;

namespace Meziantou.Framework.Yaml.Serialization.Converters;

/// <summary>Converts a custom dictionary with <see cref="string"/> keys.</summary>
internal sealed class YamlReadOnlyDictionaryConverter<TDictionary, TValue>(ConstructorInfo? constructor) : YamlReadOnlyDictionaryConverterBase<TDictionary, string, TValue>(constructor)
{
    private YamlConverter? _valueConverter;

    protected override Dictionary<string, TValue>? ReadEntries(YamlReader reader)
        => YamlDictionaryConverterHelper.ReadStringDictionary<Dictionary<string, TValue>, TValue>(
            reader,
            ref _valueConverter,
            static options => new Dictionary<string, TValue>(options.PropertyNameCaseInsensitive ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal),
            "dictionary");

    protected override void WriteEntries(YamlWriter writer, IEnumerable<KeyValuePair<string, TValue>> entries)
        => YamlDictionaryConverterHelper.WriteEntries(writer, entries, _valueConverter ??= writer.GetConverter(typeof(TValue)));
}

/// <summary>Converts a custom dictionary with a non-string key.</summary>
internal sealed class YamlReadOnlyDictionaryConverter<TDictionary, TKey, TValue>(ConstructorInfo? constructor) : YamlReadOnlyDictionaryConverterBase<TDictionary, TKey, TValue>(constructor) where TKey : notnull
{
    private YamlConverter? _keyConverter;
    private YamlConverter? _valueConverter;

    protected override Dictionary<TKey, TValue>? ReadEntries(YamlReader reader)
        => YamlDictionaryConverterHelper.ReadDictionary<Dictionary<TKey, TValue>, TKey, TValue>(
            reader,
            ref _keyConverter,
            ref _valueConverter,
            static () => new Dictionary<TKey, TValue>(),
            "dictionary");

    protected override void WriteEntries(YamlWriter writer, IEnumerable<KeyValuePair<TKey, TValue>> entries)
        => YamlDictionaryConverterHelper.WriteEntries(writer, entries, _valueConverter ??= writer.GetConverter(typeof(TValue)));
}
