using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace Meziantou.Framework.Pdf.Metadata;

/// <summary>Reads the PDF/A identification of an XMP packet (ISO 19005-2, 6.6.4): the <c>pdfaid:part</c> and <c>pdfaid:conformance</c> properties.</summary>
internal static class XmpIdentification
{
    /// <summary>The maximum depth of the elements of an XMP packet, far deeper than a real packet: a deeper one is read as a packet that is not well-formed.</summary>
    internal const int MaxDepth = 128;

    private const string PdfAIdNamespace = "http://www.aiim.org/pdfa/ns/id/";

    /// <summary>Gets the part of ISO 19005 a packet claims, or <see langword="null"/> when it claims none or is not well-formed.</summary>
    public static int? ReadPdfAPart(byte[] packet)
    {
        var settings = CreateReaderSettings();
        try
        {
            using var stream = new MemoryStream(packet, writable: false);
            using var reader = XmlReader.Create(stream, settings);
            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element)
                    continue;

                // The property is an attribute of rdf:Description (the abbreviated form) or an element
                if (reader.LocalName == "part" && reader.NamespaceURI == PdfAIdNamespace)
                    return Parse(reader.ReadElementContentAsString());

                if (reader.HasAttributes && reader.GetAttribute("part", PdfAIdNamespace) is { } attribute)
                    return Parse(attribute);
            }
        }
        catch (XmlException)
        {
        }

        return null;
    }

    /// <summary>
    /// Gets the part of ISO 19005 and the conformance level (<c>A</c>, <c>B</c>, <c>U</c>...) a packet claims;
    /// <see langword="null"/> for the values it does not claim, or both when it is not well-formed.
    /// </summary>
    public static (int? Part, string? Conformance) ReadPdfAIdentification(byte[] packet)
    {
        XDocument document;
        try
        {
            using var stream = new MemoryStream(packet, writable: false);
            using var reader = XmlReader.Create(stream, CreateReaderSettings());
            document = DepthLimitedXmlReader.Load(reader, MaxDepth);
        }
        catch (XmlException)
        {
            return (null, null);
        }

        XNamespace pdfAId = PdfAIdNamespace;
        string? GetValue(string name)
        {
            // The property is an attribute of rdf:Description (the abbreviated form) or an element
            foreach (var element in document.Descendants())
            {
                if (element.Name == pdfAId + name)
                    return element.Value.Trim();

                if (element.Attribute(pdfAId + name) is { } attribute)
                    return attribute.Value.Trim();
            }

            return null;
        }

        return (GetValue("part") is { } part ? Parse(part) : null, GetValue("conformance"));
    }

    private static XmlReaderSettings CreateReaderSettings() => new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
    };

    private static int? Parse(string text) => int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var part) ? part : null;
}
