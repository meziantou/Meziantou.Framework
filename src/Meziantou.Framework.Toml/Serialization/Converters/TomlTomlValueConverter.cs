using Meziantou.Framework.Toml.Nodes;

namespace Meziantou.Framework.Toml.Serialization.Converters;

internal sealed class TomlTomlValueConverter : TomlConverter<TomlValue>
{
    public static TomlTomlValueConverter Instance { get; } = new();

    public override TomlValue? Read(TomlReader reader)
    {
        if (reader.TokenType is TomlTokenType.StartTable or TomlTokenType.StartArray)
        {
            throw reader.CreateException($"Expected a TOML value when reading {nameof(TomlValue)} but was {reader.TokenType}.");
        }

        return (TomlValue)TomlUntypedObjectConverter.ReadNode(reader);
    }

    public override void Write(TomlWriter writer, TomlValue value)
    {
        TomlUntypedObjectConverter.Instance.Write(writer, value);
    }
}

