namespace Meziantou.Framework.Yaml.Serialization.Converters;

internal sealed class YamlArrayConverter<TElement> : YamlConverter<TElement[]?>
{
    private YamlConverter? _elementConverter;

    public override TElement[]? Read(YamlReader reader)
    {
        if (reader.TryReadAlias(out var rootAliasValue))
        {
            return (TElement[])rootAliasValue!;
        }

        if (reader.TokenType == YamlTokenType.Alias)
        {
            throw new YamlException(reader.SourceName, reader.Start, reader.End, "Aliases are not supported when deserializing into an array unless ReferenceHandling is Preserve.");
        }

        if (typeof(TElement) == typeof(byte) && YamlScalar.TryGetBinary(reader, out var bytes))
        {
            reader.Read();
            return (TElement[])(object)bytes;
        }

        if (reader.TokenType == YamlTokenType.Scalar && YamlScalar.IsNull(reader))
        {
            reader.Read();
            return null;
        }

        if (reader.TokenType != YamlTokenType.StartSequence)
        {
            throw YamlThrowHelper.ThrowExpectedSequence(reader);
        }

        _elementConverter ??= reader.GetConverter(typeof(TElement));
        var anchoredArray = reader.CreateAnchoredArray<TElement>();
        reader.Read();

        var items = new List<TElement>();
        var typedElementConverter = _elementConverter as YamlConverter<TElement>;
        while (reader.TokenType != YamlTokenType.EndSequence)
        {
            items.Add(SequenceReadHelpers.ReadElement(reader, typedElementConverter, _elementConverter));
        }

        reader.Read();
        return reader.CompleteArray(items, anchoredArray);
    }

    public override void Write(YamlWriter writer, TElement[]? value)
    {
        if (value is null)
        {
            writer.WriteNullValue();
            return;
        }

        _elementConverter ??= writer.GetConverter(typeof(TElement));

        if (writer.TryWriteReference(value))
        {
            return;
        }

        writer.WriteStartSequence();
        for (var i = 0; i < value.Length; i++)
        {
            _elementConverter.Write(writer, value[i]);
        }
        writer.WriteEndSequence();
    }
}
