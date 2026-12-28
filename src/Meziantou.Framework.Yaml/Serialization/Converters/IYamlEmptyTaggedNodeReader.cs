namespace Meziantou.Framework.Yaml.Serialization.Converters;

/// <summary>A converter that reads a tag without content, such as <c>!circle</c>, as an empty mapping when the tag selects a derived type.</summary>
internal interface IYamlEmptyTaggedNodeReader
{
    /// <summary>Moves to the start of an empty mapping when the current node is a tag of a derived type without content.</summary>
    bool TryExpandEmptyTaggedNode(YamlReader reader);
}
