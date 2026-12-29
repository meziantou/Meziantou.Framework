using System.Xml;
using System.Xml.Linq;

namespace Meziantou.Framework.Tds;

/// <summary>Loads an <see cref="XDocument"/> in a time proportional to its length, whatever its depth.</summary>
/// <remarks>
/// <see cref="XDocument.Load(XmlReader, LoadOptions)"/> adds each node to a tree that is already attached to the document, and
/// each addition walks up to the root: the time grows with the length of the document times its depth. This loader attaches an
/// element to its parent once the element is complete, when the parent itself is not attached yet.
/// </remarks>
internal static class XmlDocumentLoader
{
    private const int NodesPerCancellationCheck = 4096;

    /// <param name="convertCDataToText">Whether a CDATA section is loaded as a part of the text around it.</param>
    public static XDocument Load(string xml, XmlReaderSettings settings, bool convertCDataToText, CancellationToken cancellationToken = default)
    {
        using var reader = XmlReader.Create(new StringReader(xml), settings);
        var document = new XDocument();
        var ancestors = new Stack<XContainer>();
        var text = new StringBuilder();
        var hasText = false;
        XContainer current = document;
        var nodeCount = 0;
        while (reader.Read())
        {
            if (++nodeCount % NodesPerCancellationCheck is 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            switch (reader.NodeType)
            {
                case XmlNodeType.Text or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace:
                case XmlNodeType.CDATA when convertCDataToText:
                    _ = text.Append(reader.Value);
                    hasText = true;
                    break;

                case XmlNodeType.CDATA:
                    AddText();
                    current.Add(new XCData(reader.Value));
                    break;

                case XmlNodeType.Element:
                    AddText();

                    // XmlReader accepts the prefix of the namespace declarations, which no element can have, and XmlWriter does not
                    if (reader.Prefix is "xmlns")
                        throw new XmlException($"The element '{reader.Name}' has a reserved prefix.");

                    var isEmpty = reader.IsEmptyElement;
                    var element = new XElement(XName.Get(reader.LocalName, reader.NamespaceURI));
                    while (reader.MoveToNextAttribute())
                    {
                        // The namespace of the attribute xmlns="..." is empty for XName
                        element.Add(new XAttribute(XName.Get(reader.LocalName, reader.Prefix.Length is 0 ? "" : reader.NamespaceURI), reader.Value));
                    }

                    if (isEmpty)
                    {
                        current.Add(element);
                    }
                    else
                    {
                        ancestors.Push(current);
                        current = element;
                    }

                    break;

                case XmlNodeType.EndElement:
                    AddText();
                    if (current is XElement { IsEmpty: true })
                    {
                        // Keeps the end tag of <a></a>
                        current.Add("");
                    }

                    var parent = ancestors.Pop();
                    parent.Add(current);
                    current = parent;
                    break;

                case XmlNodeType.Comment:
                    AddText();
                    current.Add(new XComment(reader.Value));
                    break;

                case XmlNodeType.ProcessingInstruction:
                    AddText();
                    current.Add(new XProcessingInstruction(reader.Name, reader.Value));
                    break;

                case XmlNodeType.XmlDeclaration:
                    document.Declaration = new XDeclaration(reader.GetAttribute("version"), reader.GetAttribute("encoding"), reader.GetAttribute("standalone"));
                    break;
            }
        }

        AddText();
        return document;

        void AddText()
        {
            if (hasText)
            {
                current.Add(text.ToString());
                _ = text.Clear();
                hasText = false;
            }
        }
    }
}
