using Meziantou.Framework.Yaml.Events;
using Meziantou.Framework.Yaml.Nodes;

namespace Meziantou.Framework.Yaml.Serialization.Converters;

internal sealed class YamlModelNodeConverter : YamlConverter
{
    public static readonly YamlModelNodeConverter Instance = new();

    private YamlModelNodeConverter()
    {
    }

    public override bool CanConvert(Type typeToConvert)
    {
        ArgumentNullException.ThrowIfNull(typeToConvert);
        return typeof(YamlNode).IsAssignableFrom(typeToConvert);
    }

    public override object? Read(YamlReader reader, Type typeToConvert)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(typeToConvert);

        var sourceName = reader.SourceName;
        var start = reader.Start;
        var end = reader.End;

        var node = ReadNode(reader, YamlStreamDocument.CreateContext(reader.Options, reader.AliasExpansionBudget, reader.ParentDepth));
        if (node is null)
        {
            return null;
        }

        if (!typeToConvert.IsInstanceOfType(node))
        {
            throw new YamlException(sourceName, start, end, $"Cannot deserialize YAML node '{node?.GetType()}' into '{typeToConvert}'.");
        }

        return node;
    }

    public override void Write(YamlWriter writer, object? value)
    {
        ArgumentNullException.ThrowIfNull(writer);

        if (value is null)
        {
            writer.WriteNullValue();
            return;
        }

        if (value is not YamlNode node)
        {
            throw new YamlException(Mark.Empty, Mark.Empty, $"Expected a '{typeof(YamlNode)}' instance but found '{value.GetType()}'.");
        }

        WriteNode(writer, node);
    }

    private static YamlNode? ReadNode(YamlReader reader, YamlModelLoadContext context)
    {
        switch (reader.CurrentEvent)
        {
            case MappingStart mappingStart:
                return ReadMapping(reader, mappingStart, context);

            case SequenceStart sequenceStart:
                return ReadSequence(reader, sequenceStart, context);

            case Scalar scalar:
                reader.Read();
                var value = new YamlValue(scalar);
                context.CompleteAnchor(context.DeclareAnchor(scalar.Anchor), value);
                return value;

            case AnchorAlias alias:
                reader.Read();
                // The model API does not currently preserve aliases as a distinct node type, so the anchored subtree
                // is copied. That copy is what makes alias amplification possible, so charge it against a budget first.
                var anchored = context.ResolveAlias(alias.Value, alias.Start, alias.End);

                var clone = (YamlNode)anchored.DeepClone();
                clone.Anchor = null;
                return clone;

            default:
                return null;
        }
    }

    private static YamlMapping ReadMapping(YamlReader reader, MappingStart mappingStart, YamlModelLoadContext context)
    {
        var declaration = context.DeclareAnchor(mappingStart.Anchor);
        context.EnterCollection();
        reader.Read();

        var keys = new List<YamlNode>();
        var values = new List<YamlNode?>();
        while (reader.TokenType != YamlTokenType.EndMapping)
        {
            if (reader.TokenType == YamlTokenType.None)
            {
                throw new YamlException("Unexpected end of mapping while loading YAML model.");
            }

            var key = ReadNode(reader, context);
            var value = ReadNode(reader, context);

            if (key is null || value is null)
            {
                throw new YamlException("Unexpected end of mapping while loading YAML model.");
            }

            keys.Add(key);
            values.Add(value);
        }

        var mappingEnd = reader.CurrentEvent as MappingEnd
            ?? throw new YamlException(reader.SourceName, reader.Start, reader.End, "Expected the end of a YAML mapping.");
        reader.Read();

        var mapping = new YamlMapping(mappingStart, mappingEnd, keys, values);
        context.ExitCollection();
        context.CompleteAnchor(declaration, mapping);
        return mapping;
    }

    private static YamlSequence ReadSequence(YamlReader reader, SequenceStart sequenceStart, YamlModelLoadContext context)
    {
        var declaration = context.DeclareAnchor(sequenceStart.Anchor);
        context.EnterCollection();
        reader.Read();

        var contents = new List<YamlNode>();
        while (reader.TokenType != YamlTokenType.EndSequence)
        {
            if (reader.TokenType == YamlTokenType.None)
            {
                throw new YamlException("Unexpected end of sequence while loading YAML model.");
            }

            var item = ReadNode(reader, context);
            if (item is not null)
            {
                contents.Add(item);
            }
        }

        var sequenceEnd = reader.CurrentEvent as SequenceEnd
            ?? throw new YamlException(reader.SourceName, reader.Start, reader.End, "Expected the end of a YAML sequence.");
        reader.Read();

        var sequence = new YamlSequence(sequenceStart, sequenceEnd, contents);
        context.ExitCollection();
        context.CompleteAnchor(declaration, sequence);
        return sequence;
    }

    private static void WriteNodeProperties(YamlWriter writer, YamlNode element)
    {
        if (element.Anchor is not null)
        {
            writer.WriteAnchor(element.Anchor);
        }

        if (element.Tag is { } tag)
        {
            // A parsed tag is resolved, such as "tag:yaml.org,2002:str", which is not valid YAML syntax on its own.
            // A tag set on the model can also use the "!!" shorthand.
            if (tag.StartsWith("!!", StringComparison.Ordinal))
            {
                tag = "tag:yaml.org,2002:" + tag[2..];
            }

            writer.WriteResolvedTag(tag);
        }
    }

    private static void WriteNode(YamlWriter writer, YamlNode node)
    {
        if (node is YamlNode element)
        {
            WriteNodeProperties(writer, element);
        }

        switch (node)
        {
            case YamlValue scalar:
                // The style tells a quoted "42", which is a string, from the plain number 42.
                writer.WriteScalar(scalar.Value, scalar.Style);
                return;

            case YamlSequence sequence:
                writer.WriteStartSequence();
                for (var i = 0; i < sequence.Count; i++)
                {
                    WriteNode(writer, sequence[i]);
                }
                writer.WriteEndSequence();
                return;

            case YamlMapping mapping:
                writer.WriteStartMapping();
                for (var i = 0; i < mapping.Count; i++)
                {
                    var pair = ((IList<KeyValuePair<YamlNode, YamlNode?>>)mapping)[i];
                    if (pair.Key is YamlValue keyValue)
                    {
                        WriteNodeProperties(writer, keyValue);
                        writer.WritePropertyName(keyValue.Value, keyValue.Style);
                    }
                    else
                    {
                        // A collection key, such as "[a, b]: value", is written as an explicit key ("? key")
                        WriteNode(writer, pair.Key);
                    }

                    if (pair.Value is null)
                    {
                        writer.WriteNullValue();
                        continue;
                    }

                    WriteNode(writer, pair.Value);
                }
                writer.WriteEndMapping();
                return;

            default:
                throw new YamlException(Mark.Empty, Mark.Empty, $"Unsupported YAML node type '{node.GetType()}'.");
        }
    }
}
