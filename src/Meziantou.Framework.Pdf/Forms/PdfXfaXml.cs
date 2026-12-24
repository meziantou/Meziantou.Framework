using System.Text;
using System.Xml;
using System.Xml.Linq;
using Meziantou.Framework.Pdf.Metadata;

namespace Meziantou.Framework.Pdf;

/// <summary>Reads and writes the XML of the XFA packets, without processing document type definitions.</summary>
internal static class PdfXfaXml
{
    public const string XdpNamespace = "http://ns.adobe.com/xdp/";
    public const string DataNamespace = "http://www.xfa.org/schema/xfa-data/1.0/";
    public const string TemplateNamespacePrefix = "http://www.xfa.org/schema/xfa-template/";

    // Far deeper than a real packet, and than the paths of the data (PdfXfaPath): the library reads the data it writes
    private const int MaxDepth = 512;

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    public static XDocument Load(byte[] data)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 256L * 1024 * 1024,
        };

        // The text is decoded before it is parsed, as UTF-8 unless a byte order mark tells otherwise (XFA 3.3 writes the
        // packets in UTF-8): the encoding of the XML declaration is not switched to
        XDocument document;
        try
        {
            using var stream = new MemoryStream(data, writable: false);
            using var text = new StreamReader(stream, Utf8, detectEncodingFromByteOrderMarks: true);
            using var reader = XmlReader.Create(text, settings);
            document = DepthLimitedXmlReader.Load(reader, MaxDepth, LoadOptions.PreserveWhitespace);
        }
        catch (XmlException ex)
        {
            throw new InvalidPdfContentException("The XFA packet is not a well-formed XML document, or is nested too deep: " + ex.Message, ex);
        }

        // The reader accepts the elements of the reserved xmlns prefix, which XML cannot write back
        if (document.Root?.DescendantsAndSelf().Any(element => element.Name.Namespace == XNamespace.Xmlns) is true)
            throw new InvalidPdfContentException("The XFA packet has an element of the reserved prefix 'xmlns'");

        return document;
    }

    public static byte[] Serialize(XDocument document)
    {
        var settings = new XmlWriterSettings
        {
            Encoding = Utf8,
            OmitXmlDeclaration = document.Declaration is null,
            NewLineHandling = NewLineHandling.Entitize,
            Indent = false,
        };

        using var output = new MemoryStream();
        using (var writer = XmlWriter.Create(output, settings))
        {
            document.Save(writer);
        }

        return output.ToArray();
    }

    /// <summary>Copies an element out of its document, with the prefixes its ancestors declare for the namespaces of its names.</summary>
    public static XElement Detach(XElement element)
    {
        var copy = new XElement(element);
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var descendant in copy.DescendantsAndSelf())
        {
            used.Add(descendant.Name.NamespaceName);
            foreach (var attribute in descendant.Attributes())
            {
                used.Add(attribute.Name.NamespaceName);
            }
        }

        for (var ancestor = element.Parent; ancestor is not null; ancestor = ancestor.Parent)
        {
            foreach (var attribute in ancestor.Attributes())
            {
                // The default namespace is not copied: the names of the elements carry their namespaces
                if (attribute.IsNamespaceDeclaration && attribute.Name.Namespace == XNamespace.Xmlns && used.Contains(attribute.Value) && copy.Attribute(attribute.Name) is null)
                {
                    copy.Add(new XAttribute(attribute.Name, attribute.Value));
                }
            }
        }

        return copy;
    }
}
