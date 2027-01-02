using System.Buffers;
using System.Xml.Linq;
using System.Xml;

namespace Meziantou.Framework.HumanReadable.ValueFormatters;

/// <summary>Formats XML values for human-readable output.</summary>
public sealed class XmlFormatter : ValueFormatter
{
    // XML does not read these characters as line feeds, but the text writer writes them as line breaks
    private static readonly SearchValues<char> UnicodeLineBreaks = SearchValues.Create("\u0085\u2028\u2029");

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

            writer.WriteValue(EscapeUnicodeLineBreaks(sb.ToString()));
        }
        catch (Exception ex) when (ex is not HumanReadableSerializerException)
        {
            // The value could not be parsed or reformatted: fall back to the raw text.
            // HumanReadableSerializerException is this library's own signal (for example
            // MaxDepth) and must not be turned into a silent formatting fallback.
            writer.WriteValue(value);
        }
    }

    // Replaces the Unicode line breaks of the texts and of the attribute values by character references. The comments, the CDATA sections,
    // the processing instructions and the document type are written as is, as a reference is not recognized there.
    // The text comes from XmlWriter, so it is well-formed, and '<' is always the start of a markup.
    private static string EscapeUnicodeLineBreaks(string xml)
    {
        if (!xml.AsSpan().ContainsAny(UnicodeLineBreaks))
            return xml;

        var sb = new StringBuilder(xml.Length + 32);
        var index = 0;
        while (index < xml.Length)
        {
            var verbatimLength = GetVerbatimMarkupLength(xml.AsSpan(index));
            if (verbatimLength > 0)
            {
                sb.Append(xml, index, verbatimLength);
                index += verbatimLength;
                continue;
            }

            // Up to the next markup. A tag is not different from a text: these characters are only in its attribute values.
            var nextMarkup = xml.IndexOf('<', index + 1, StringComparison.Ordinal);
            var end = nextMarkup < 0 ? xml.Length : nextMarkup;
            var remaining = xml.AsSpan(index, end - index);
            while (remaining.IndexOfAny(UnicodeLineBreaks) is >= 0 and var position)
            {
                sb.Append(remaining[..position]).Append(CultureInfo.InvariantCulture, $"&#x{(int)remaining[position]:X};");
                remaining = remaining[(position + 1)..];
            }

            sb.Append(remaining);
            index = end;
        }

        return sb.ToString();
    }

    // Returns 0 when the text does not start with a comment, a CDATA section, a processing instruction or a document type
    private static int GetVerbatimMarkupLength(ReadOnlySpan<char> xml)
    {
        if (xml.StartsWith("<?", StringComparison.Ordinal))
            return GetEnd(xml, "?>");

        if (!xml.StartsWith("<!", StringComparison.Ordinal))
            return 0;

        if (xml.StartsWith("<!--", StringComparison.Ordinal))
            return "<!--".Length + GetEnd(xml["<!--".Length..], "-->");

        if (xml.StartsWith("<![CDATA[", StringComparison.Ordinal))
            return GetEnd(xml, "]]>");

        // A document type ends at the '>' that is not in a declaration, a literal, a comment or a processing instruction of its internal subset
        var depth = 0;
        var index = 0;
        while (index < xml.Length)
        {
            switch (xml[index])
            {
                case '<' when xml[index..].StartsWith("<!--", StringComparison.Ordinal) || xml[index..].StartsWith("<?", StringComparison.Ordinal):
                    index += GetVerbatimMarkupLength(xml[index..]);
                    continue;

                case '<':
                    depth++;
                    break;

                case '>':
                    depth--;
                    if (depth is 0)
                        return index + 1;

                    break;

                case '"' or '\'':
                    index += 1 + GetEnd(xml[(index + 1)..], xml.Slice(index, 1));
                    continue;
            }

            index++;
        }

        return xml.Length;

        static int GetEnd(ReadOnlySpan<char> text, ReadOnlySpan<char> terminator)
        {
            var position = text.IndexOf(terminator, StringComparison.Ordinal);
            return position < 0 ? text.Length : position + terminator.Length;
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
