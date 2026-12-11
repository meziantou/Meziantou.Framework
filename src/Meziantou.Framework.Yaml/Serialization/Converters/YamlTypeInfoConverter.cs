namespace Meziantou.Framework.Yaml.Serialization.Converters;

/// <summary>Converts the values of a type with the metadata of a <see cref="YamlSerializerContext"/>.</summary>
/// <remarks>
/// The converters of collections and the generated code ask the reader or the writer for the converter of an object type.
/// The metadata generated for the type is used rather than the reflection-based converter, so that the trimmer can remove
/// the latter. The reflection-based converter is only given when reflection is enabled: it populates the instances the
/// metadata cannot populate, and describes the keys of the type to the converter of a union.
/// </remarks>
internal sealed class YamlTypeInfoConverter : YamlConverter, IYamlUnionCaseShapeProvider
{
    private readonly YamlTypeInfo _typeInfo;
    private readonly YamlConverter? _reflectionConverter;

    public YamlTypeInfoConverter(YamlTypeInfo typeInfo, YamlConverter? reflectionConverter)
    {
        _typeInfo = typeInfo;
        _reflectionConverter = reflectionConverter;
    }

    public override bool CanConvert(Type typeToConvert) => typeToConvert == _typeInfo.Type;

    public override object? Read(YamlReader reader, Type typeToConvert) => _typeInfo.ReadAsObject(reader);

    public override void Write(YamlWriter writer, object? value) => _typeInfo.Write(writer, value);

    public override bool CanPopulate(Type typeToConvert)
    {
        ArgumentNullException.ThrowIfNull(typeToConvert);
        return typeToConvert == _typeInfo.Type && (_typeInfo.CanPopulate || (_reflectionConverter?.CanPopulate(typeToConvert) ?? false));
    }

    public override object? Populate(YamlReader reader, Type typeToConvert, object existingValue)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(typeToConvert);
        ArgumentNullException.ThrowIfNull(existingValue);

        if (_typeInfo.CanPopulate)
        {
            return _typeInfo.PopulateAsObject(reader, existingValue);
        }

        if (_reflectionConverter is not null)
        {
            return _reflectionConverter.Populate(reader, typeToConvert, existingValue);
        }

        return base.Populate(reader, typeToConvert, existingValue);
    }

    IReadOnlyList<YamlUnionCaseProperty>? IYamlUnionCaseShapeProvider.GetUnionCaseProperties(YamlReaderWriterBase readerWriter, out bool disallowUnmappedProperties)
    {
        if (_reflectionConverter is IYamlUnionCaseShapeProvider shapeProvider)
        {
            return shapeProvider.GetUnionCaseProperties(readerWriter, out disallowUnmappedProperties);
        }

        disallowUnmappedProperties = false;
        return null;
    }
}
