using System.Xml.Linq;

namespace Meziantou.Framework.Pdf.Metadata;

/// <summary>
/// Removes from an XMP packet the properties that change each time a producer writes the same document: the dates, the
/// identifiers and the names of the libraries, as elements or as attributes (the abbreviated form), at any depth (the
/// events of <c>xmpMM:History</c>, the references of <c>xmpMM:DerivedFrom</c>).
/// </summary>
internal static class XmpNormalizer
{
    private static readonly XNamespace Rdf = XmpPacketWriter.RdfNamespace;
    private static readonly XNamespace XmpMediaManagement = "http://ns.adobe.com/xap/1.0/mm/";
    private static readonly XNamespace ResourceEvent = "http://ns.adobe.com/xap/1.0/sType/ResourceEvent#";
    private static readonly XNamespace ResourceReference = "http://ns.adobe.com/xap/1.0/sType/ResourceRef#";

    private static readonly Dictionary<XName, (PdfNormalizationChangeKind Kind, string Name)> VolatileProperties = new()
    {
        [XmpInformation.CreationDateName] = (PdfNormalizationChangeKind.Date, "xmp:CreateDate"),
        [XmpInformation.ModificationDateName] = (PdfNormalizationChangeKind.Date, "xmp:ModifyDate"),
        [XNamespace.Get(XmpPacketWriter.XmpNamespace) + "MetadataDate"] = (PdfNormalizationChangeKind.Date, "xmp:MetadataDate"),
        [XNamespace.Get(XmpPacketWriter.DublinCoreNamespace) + "date"] = (PdfNormalizationChangeKind.Date, "dc:date"),
        [ResourceEvent + "when"] = (PdfNormalizationChangeKind.Date, "stEvt:when"),
        [ResourceReference + "lastModifyDate"] = (PdfNormalizationChangeKind.Date, "stRef:lastModifyDate"),
        [XmpInformation.ProducerName] = (PdfNormalizationChangeKind.Producer, "pdf:Producer"),
        [XNamespace.Get(XmpPacketWriter.MetaNamespace) + "xmptk"] = (PdfNormalizationChangeKind.Producer, "x:xmptk"),
        [XmpMediaManagement + "DocumentID"] = (PdfNormalizationChangeKind.XmpIdentifier, "xmpMM:DocumentID"),
        [XmpMediaManagement + "InstanceID"] = (PdfNormalizationChangeKind.XmpIdentifier, "xmpMM:InstanceID"),
        [XmpMediaManagement + "OriginalDocumentID"] = (PdfNormalizationChangeKind.XmpIdentifier, "xmpMM:OriginalDocumentID"),
        [ResourceEvent + "instanceID"] = (PdfNormalizationChangeKind.XmpIdentifier, "stEvt:instanceID"),
        [ResourceReference + "instanceID"] = (PdfNormalizationChangeKind.XmpIdentifier, "stRef:instanceID"),
        [ResourceReference + "documentID"] = (PdfNormalizationChangeKind.XmpIdentifier, "stRef:documentID"),
        [ResourceReference + "originalDocumentID"] = (PdfNormalizationChangeKind.XmpIdentifier, "stRef:originalDocumentID"),
    };

    /// <summary>Normalizes a packet.</summary>
    /// <param name="packet">The packet.</param>
    /// <param name="removed">The properties removed, one item for each value.</param>
    /// <returns>The new packet, or <see langword="null"/> when the data is not a well-formed XMP packet.</returns>
    public static byte[]? Normalize(byte[] packet, out List<(PdfNormalizationChangeKind Kind, string Name)> removed)
    {
        removed = [];
        if (XmpPacketWriter.Parse(packet, ignoreWhitespace: true)?.Root is not { } root || !root.DescendantsAndSelf(Rdf + "RDF").Any())
            return null;

        // The list is made first: the elements change. An element is removed with all the others of its parent, as
        // removing them one by one looks for each of them from the end of the parent.
        foreach (var element in root.DescendantsAndSelf().ToArray())
        {
            var attributes = element.Attributes().Where(attribute => !VolatileProperties.ContainsKey(attribute.Name)).ToArray();
            if (attributes.Length != element.Attributes().Count())
            {
                removed.AddRange(element.Attributes().Where(attribute => VolatileProperties.ContainsKey(attribute.Name)).Select(attribute => VolatileProperties[attribute.Name]));
                element.ReplaceAttributes(attributes);
            }

            if (element.Elements().Any(child => VolatileProperties.ContainsKey(child.Name)))
            {
                removed.AddRange(element.Elements().Where(child => VolatileProperties.ContainsKey(child.Name)).Select(child => VolatileProperties[child.Name]));
                element.ReplaceNodes(element.Nodes().Where(node => node is not XElement child || !VolatileProperties.ContainsKey(child.Name)).ToArray());
            }

            // The resource described can be the identifier of the file (ISO 16684-1, 7.4); it can also be empty
            if (element.Name == Rdf + "Description" && element.Attribute(Rdf + "about") is { } about && about.Value.StartsWith("uuid:", StringComparison.OrdinalIgnoreCase))
            {
                about.Value = "";
                removed.Add((PdfNormalizationChangeKind.XmpIdentifier, "rdf:about"));
            }
        }

        return XmpPacketWriter.WritePacket(root, padding: 0);
    }
}
