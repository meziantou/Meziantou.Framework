using Meziantou.Framework.Toml.Nodes;

namespace Meziantou.Framework.Toml.Serialization.Converters;

// A TomlElement read from the document is a copy that does not depend on the reader
internal sealed class TomlTomlElementConverter : TomlConverter<TomlElement>
{
    public static TomlTomlElementConverter Instance { get; } = new();

    public override TomlElement Read(TomlReader reader)
    {
        var node = TomlUntypedObjectConverter.ReadNode(reader);
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        using (var writer = new Utf8TomlWriter(buffer))
        {
            if (node is TomlTable table)
            {
                table.WriteTo(writer);
            }
            else
            {
                throw reader.CreateException($"Only a table can be read as a {nameof(TomlElement)}.");
            }
        }

        using var document = TomlDocument.Parse(buffer.WrittenMemory);
        return document.RootElement.Clone();
    }

    public override void Write(TomlWriter writer, TomlElement value)
    {
        TomlUntypedObjectConverter.Instance.Write(writer, TomlNode.Create(value));
    }
}
