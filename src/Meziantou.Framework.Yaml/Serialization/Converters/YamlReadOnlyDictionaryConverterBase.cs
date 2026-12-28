using System.Reflection;

namespace Meziantou.Framework.Yaml.Serialization.Converters;

/// <summary>Converts a custom dictionary created from its entries, see <see cref="YamlReadOnlyCollectionShape"/>.</summary>
internal abstract class YamlReadOnlyDictionaryConverterBase<TDictionary, TKey, TValue> : YamlConverter<TDictionary> where TKey : notnull
{
    private readonly Func<Dictionary<TKey, TValue>, TDictionary>? _create;

    protected YamlReadOnlyDictionaryConverterBase(ConstructorInfo? constructor)
    {
        if (constructor is null)
            return;

#pragma warning disable RS0030 // The constructor of the F# map accepts the tuples of F#, which are Tuple<T1, T2>
        var acceptsTuples = constructor.GetParameters()[0].ParameterType == typeof(IEnumerable<Tuple<TKey, TValue>>);
        _create = dictionary =>
        {
            object?[] arguments = [acceptsTuples ? dictionary.Select(static entry => Tuple.Create(entry.Key, entry.Value)) : dictionary];
            return (TDictionary)YamlReadOnlyCollectionFactory.Invoke(constructor, arguments);
        };
#pragma warning restore RS0030
    }

    protected abstract Dictionary<TKey, TValue>? ReadEntries(YamlReader reader);

    protected abstract void WriteEntries(YamlWriter writer, IEnumerable<KeyValuePair<TKey, TValue>> entries);

    public override TDictionary? Read(YamlReader reader)
    {
        if (reader.TryReadAlias(out var aliasValue))
            return YamlThrowHelper.CastAliasValue<TDictionary>(reader, aliasValue);

        var anchor = reader.Anchor;
        var dictionary = ReadEntries(reader);
        if (dictionary is null)
            return default;

        if (_create is null)
            throw YamlReadOnlyCollectionFactory.CreateNotSupportedException(typeof(TDictionary));

        var result = _create(dictionary);
        if (anchor is not null && result is not null)
        {
            reader.RegisterAnchor(anchor, result);
        }

        return result;
    }

    public override void Write(YamlWriter writer, TDictionary value)
    {
        if (value is null)
        {
            writer.WriteNullValue();
            return;
        }

        if (!typeof(TDictionary).IsValueType && writer.TryWriteReference(value))
            return;

        WriteEntries(writer, (IEnumerable<KeyValuePair<TKey, TValue>>)value);
    }
}
