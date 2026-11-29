using Meziantou.Framework.Toml.Nodes;

namespace Meziantou.Framework.Toml.Serialization.Converters;

internal sealed class TomlTomlNodeConverter : TomlConverter<TomlNode>
{
    public static TomlTomlNodeConverter Instance { get; } = new();

    public override TomlNode? Read(TomlReader reader) => TomlUntypedObjectConverter.ReadNode(reader);

    public override void Write(TomlWriter writer, TomlNode value)
    {
        TomlUntypedObjectConverter.Instance.Write(writer, value);
    }
}
