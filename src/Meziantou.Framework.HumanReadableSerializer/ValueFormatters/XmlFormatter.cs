using System.Xml.Linq;
using System.Xml;

namespace Meziantou.Framework.HumanReadable.ValueFormatters;

/// <summary>Formats XML values for human-readable output.</summary>
public sealed class XmlFormatter : ValueFormatter
{
    private readonly XmlFormatterOptions _options;

    /// <summary>Initializes a new instance of the <see cref="XmlFormatter"/> class with default options.</summary>
    public XmlFormatter()
        : this(options: null)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="XmlFormatter"/> class with the specified options.</summary>
    /// <param name="options">The formatting options.</param>
    public XmlFormatter(XmlFormatterOptions? options)
    {
        _options = options ?? new();
    }

    public override void Format(HumanReadableTextWriter writer, string? value, HumanReadableSerializerOptions options)
    {
        if (value is null)
        {
            writer.WriteNullValue();
            return;
        }

        try
        {
            var document = XDocument.Parse(value, LoadOptions.PreserveWhitespace);
            if (_options.WriteIndented)
            {
                RemoveFormattingWhitespace(document);
            }

            if (_options.OrderAttributes)
            {
                foreach (var element in document.Descendants())
                {
                    var sortedAttributes = element.Attributes()
                        .OrderBy(a => a.Name.NamespaceName, StringComparer.Ordinal)
                        .ThenBy(a => a.Name.LocalName, StringComparer.Ordinal)
                        .ToArray();

                    element.RemoveAttributes();
                    element.Add(sortedAttributes);
                }
            }

            var sb = new StringBuilder(capacity: value.Length);
            var settings = new XmlWriterSettings
            {
                Indent = _options.WriteIndented,
                IndentChars = "  ",
                NamespaceHandling = NamespaceHandling.OmitDuplicates,
                Async = false,
                CheckCharacters = false,

                // The line breaks written as character references (e.g. &#13; or &#10; in an attribute) are part of the value,
                // and would be normalized to a space or a line feed by a parser if they were written as is
                NewLineHandling = NewLineHandling.Entitize,
                NewLineOnAttributes = false,
                OmitXmlDeclaration = true,
            };

            using (var xmlWriter = XmlWriter.Create(sb, settings))
            {
                document.WriteTo(xmlWriter);
            }

            writer.WriteValue(sb.ToString());
        }
        catch (Exception ex) when (ex is not HumanReadableSerializerException)
        {
            // The value could not be parsed or reformatted: fall back to the raw text.
            // HumanReadableSerializerException is this library's own signal (for example
            // MaxDepth) and must not be turned into a silent formatting fallback.
            writer.WriteValue(value);
        }
    }

    // Removes the whitespace that only indents the elements, which the writer replaces with its own indentation: the whitespace between the
    // child elements of an element that has no other text. The whitespace of an element without child elements, of an element
    // that contains both text and elements (including its descendants) and of an element with xml:space="preserve" is part of the document.
    private static void RemoveFormattingWhitespace(XDocument document)
    {
        RemoveWhitespace(document);

        var elements = new Stack<(XElement Element, bool PreserveWhitespace)>();
        if (document.Root is not null)
        {
            elements.Push((document.Root, false));
        }

        while (elements.TryPop(out var item))
        {
            var (element, preserveWhitespace) = item;

            // The XML reader and the XML writer ignore the whitespace around the value of this attribute
            preserveWhitespace = element.Attribute(XNamespace.Xml + "space")?.Value.Trim(' ', '\t', '\r', '\n') switch
            {
                "preserve" => true,
                "default" => false,
                _ => preserveWhitespace,
            };

            preserveWhitespace |= !element.HasElements || element.Nodes().Any(node => node is XText text && !IsFormattingWhitespace(text));
            foreach (var child in element.Elements())
            {
                elements.Push((child, preserveWhitespace));
            }

            if (!preserveWhitespace)
            {
                RemoveWhitespace(element);
            }
            else if (element.FirstNode is not null)
            {
                // The writer indents the child nodes until it writes a text, even an empty one
                element.AddFirst(new XText(""));
            }
        }

        // XNode.Remove looks for the node from the first one of its parent, so the other nodes are added again instead
        static void RemoveWhitespace(XContainer container)
        {
            var nodes = container.Nodes().ToArray();
            var remainingNodes = Array.FindAll(nodes, node => node is not XText text || !IsFormattingWhitespace(text));
            if (remainingNodes.Length == nodes.Length)
                return;

            container.RemoveNodes();
            foreach (var node in remainingNodes)
            {
                container.Add(node);
            }
        }

        // A CDATA section is never used to indent elements. XML has fewer whitespace characters than Unicode (e.g. a no-break space is a text).
        static bool IsFormattingWhitespace(XText text) => text is not XCData && text.Value.AsSpan().IndexOfAnyExcept(" \t\r\n") < 0;
    }
}
