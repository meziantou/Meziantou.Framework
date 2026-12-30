using System.Xml;
using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging.Fuzz;

/// <summary>
/// The reference of the <c>imaging-gain-map-xmp</c> target: <see cref="GainMapMetadataReader"/> and <see cref="GainMapMetadataWriter"/>
/// as they were when they read the packets with <see cref="XmlReader"/> and <see cref="XmlDocument"/>.
/// </summary>
internal static class XmlDocumentGainMapMetadata
{
    private const string GainMapNamespace = "http://ns.adobe.com/hdr-gain-map/1.0/";
    private const string RdfNamespace = GainMapMetadataWriter.RdfNamespace;

    /// <summary>Merges a description into a packet.</summary>
    /// <returns>The text of the document. The previous implementation wrote it with <see cref="XmlWriter"/>, which changes some parts of it, such as the encoding of the declaration.</returns>
    public static string Merge(string packet, string description)
    {
        var document = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
        using (var input = new StringReader(packet))
        using (var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
        {
            document.Load(reader);
        }

        var rdf = document.GetElementsByTagName("RDF", RdfNamespace).Cast<XmlElement>().FirstOrDefault()
            ?? throw new InvalidImageContentException("The XMP packet has no rdf:RDF element.", ImageFormat.Unknown);

        foreach (var existing in rdf.ChildNodes.OfType<XmlElement>().ToList())
        {
            if (existing.LocalName is not "Description" || existing.NamespaceURI is not RdfNamespace)
                continue;

            foreach (var attribute in existing.Attributes.Cast<XmlAttribute>().Where(IsGainMapNode).ToList())
            {
                existing.Attributes.Remove(attribute);
            }

            foreach (var child in existing.ChildNodes.OfType<XmlElement>().Where(IsGainMapNode).ToList())
            {
                existing.RemoveChild(child);
            }
        }

        var fragment = new XmlDocument { XmlResolver = null };
        fragment.LoadXml(description);
        rdf.AppendChild(document.ImportNode(fragment.DocumentElement!, deep: true));

        return document.OuterXml;

        static bool IsGainMapNode(XmlNode node) => GainMapMetadataWriter.IsGainMapNamespace(node.NamespaceURI);
    }

    public static void ReadXmpProperties(string xmp, Dictionary<string, List<string>> properties)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreWhitespace = true,
            IgnoreProcessingInstructions = true,
            ConformanceLevel = ConformanceLevel.Fragment,
        };

        using var stream = new StringReader(xmp);
        using var reader = XmlReader.Create(stream, settings);
        while (reader.Read())
        {
            if (reader.NodeType is not XmlNodeType.Element)
                continue;

            if (reader.NamespaceURI is GainMapNamespace)
            {
                // An element: a number, or a sequence (rdf:Seq) of numbers
                var name = reader.LocalName;
                var values = new List<string>();
                if (!reader.IsEmptyElement)
                {
                    var depth = reader.Depth;
                    while (reader.Read() && reader.Depth > depth)
                    {
                        if (reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA)
                            values.Add(reader.Value.Trim());
                    }
                }

                if (values.Count > 0)
                    properties[name] = values;

                continue;
            }

            if (reader.LocalName is "Description" && reader.NamespaceURI is RdfNamespace && reader.MoveToFirstAttribute())
            {
                do
                {
                    if (reader.NamespaceURI is GainMapNamespace)
                        properties[reader.LocalName] = [reader.Value.Trim()];
                }
                while (reader.MoveToNextAttribute());

                reader.MoveToElement();
            }
        }
    }
}
