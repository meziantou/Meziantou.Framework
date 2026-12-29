using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Metadata;

/// <summary>
/// Writes the XMP packet of a document (ISO 32000-2, 14.3.2; ISO 16684-1) from its information dictionary: the
/// Dublin Core, PDF and XMP basic schemas, and the extra properties of the conformance levels. The other properties
/// of the existing packet, such as custom schemas and their PDF/A extension schemas, are kept.
/// </summary>
internal static class XmpPacketWriter
{
    internal const string MetaNamespace = "adobe:ns:meta/";
    internal const string RdfNamespace = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    internal const string DublinCoreNamespace = "http://purl.org/dc/elements/1.1/";
    internal const string PdfNamespace = "http://ns.adobe.com/pdf/1.3/";
    internal const string XmpNamespace = "http://ns.adobe.com/xap/1.0/";
    private const string PdfUAIdNamespace = "http://www.aiim.org/pdfua/ns/id/";
    private const string PdfAExtensionNamespace = "http://www.aiim.org/pdfa/ns/extension/";
    private const string PdfASchemaNamespace = "http://www.aiim.org/pdfa/ns/schema#";
    private const string PdfAPropertyNamespace = "http://www.aiim.org/pdfa/ns/property#";
    private const string PdfATypeNamespace = "http://www.aiim.org/pdfa/ns/type#";
    private const string PdfAFieldNamespace = "http://www.aiim.org/pdfa/ns/field#";

    private static readonly XNamespace Rdf = RdfNamespace;
    private static readonly XNamespace DublinCore = DublinCoreNamespace;
    private static readonly XNamespace PdfAExtension = PdfAExtensionNamespace;
    private static readonly XNamespace PdfASchema = PdfASchemaNamespace;
    private static readonly XNamespace PdfAProperty = PdfAPropertyNamespace;

    private static readonly XmpExtensionSchema PdfUAExtensionSchema = new(
        "PDF/UA Universal Accessibility Schema",
        PdfUAIdNamespace,
        "pdfuaid",
        [new XmpExtensionProperty("part", "Integer", "internal", "Indicates which part of ISO 14289 standard is followed")]);

    /// <summary>Writes the packet.</summary>
    /// <param name="information">The document information.</param>
    /// <param name="extraProperties">The properties of the conformance levels.</param>
    /// <param name="describePdfUA">
    /// Whether the PDF/UA identification is described by an extension schema (ISO 19005-2, 6.6.2.3): PDF/A-2 and PDF/A-3
    /// only know the schemas of XMP 2005.
    /// </param>
    /// <param name="existingPacket">
    /// The current packet of the document, or <see langword="null"/>: its properties that the information and the extra
    /// properties do not set are kept.
    /// </param>
    /// <param name="replacedNamespaces">The namespaces whose properties of the existing packet are removed, such as the PDF/A identification.</param>
    /// <param name="padding">The number of whitespace bytes before the end of the packet, which lets an editor update the packet in place.</param>
    /// <param name="extensionSchemas">
    /// The PDF/A extension schemas that describe the extra properties (ISO 19005-2, 6.6.2.3): they replace the schemas
    /// of the same namespace of the existing packet.
    /// </param>
    /// <param name="keepMissingInformation">
    /// Whether the title, the author and the other values that only the existing packet has are kept, unless they were
    /// removed from the information; otherwise, they are removed.
    /// </param>
    /// <returns>The packet.</returns>
    public static byte[] Write(PdfDocumentInformation information, IReadOnlyList<XmpProperty> extraProperties, bool describePdfUA = false, XDocument? existingPacket = null, IReadOnlyCollection<string>? replacedNamespaces = null, int padding = 0, IReadOnlyList<XmpExtensionSchema>? extensionSchemas = null, bool keepMissingInformation = false)
    {
        var existingInformation = existingPacket is null ? null : XmpInformation.Read(existingPacket);
        var description = new XElement(Rdf + "Description", new XAttribute(Rdf + "about", ""));

        // The prefix of the description itself: the existing packet can give it to another namespace
        var prefixes = new Dictionary<string, string>(StringComparer.Ordinal) { ["rdf"] = RdfNamespace };
        void Declare(string prefix, string ns)
        {
            if (prefix.Length > 0 && prefixes.TryAdd(prefix, ns))
            {
                description.Add(new XAttribute(XNamespace.Xmlns + prefix, ns));
            }
        }

        Declare("dc", DublinCoreNamespace);
        Declare("pdf", PdfNamespace);
        Declare("xmp", XmpNamespace);
        foreach (var property in extraProperties)
        {
            Declare(property.Prefix, property.Namespace);
        }

        // The properties of the information are written below, so that the packet and the information dictionary agree
        // (ISO 19005-2, 6.6.2.1)
        var managed = new HashSet<XName>
        {
            DublinCore + "format",
            XmpInformation.TitleName,
            XmpInformation.AuthorName,
            XmpInformation.SubjectName,
            XmpInformation.KeywordsName,
            XmpInformation.ProducerName,
            XmpInformation.TrappedName,
            XmpInformation.CreatorName,
            XmpInformation.CreationDateName,
            XmpInformation.ModificationDateName,
        };
        var replaced = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in extraProperties)
        {
            replaced.Add(property.Namespace);
        }

        if (replacedNamespaces is not null)
        {
            replaced.UnionWith(replacedNamespaces);
        }

        bool IsKept(XName name) => !managed.Contains(name) && !replaced.Contains(name.NamespaceName);

        var describedNamespaces = new HashSet<string>(StringComparer.Ordinal);
        if (describePdfUA)
        {
            describedNamespaces.Add(PdfUAIdNamespace);
        }

        if (extensionSchemas is not null)
        {
            foreach (var schema in extensionSchemas)
            {
                describedNamespaces.Add(schema.NamespaceUri);
            }
        }

        var keptProperties = new List<XElement>();
        var schemaElements = new List<XElement>();
        if (existingPacket is not null)
        {
            foreach (var existingDescription in GetDescriptions(existingPacket))
            {
                foreach (var attribute in existingDescription.AncestorsAndSelf().SelectMany(element => element.Attributes()).Where(attribute => attribute.IsNamespaceDeclaration))
                {
                    // A default namespace has no prefix: the elements kept that are in it declare it
                    if (attribute.Name.Namespace == XNamespace.Xmlns && attribute.Value is not (RdfNamespace or MetaNamespace))
                    {
                        Declare(attribute.Name.LocalName, attribute.Value);
                    }
                }

                // The abbreviated form: the simple properties are attributes of rdf:Description
                foreach (var attribute in existingDescription.Attributes())
                {
                    if (!attribute.IsNamespaceDeclaration && attribute.Name.Namespace != XNamespace.None && attribute.Name.Namespace != Rdf && attribute.Name.Namespace != XNamespace.Xml && IsKept(attribute.Name))
                    {
                        keptProperties.Add(new XElement(attribute.Name, attribute.Value));
                    }
                }

                foreach (var element in existingDescription.Elements())
                {
                    if (element.Name == PdfAExtension + "schemas")
                    {
                        // The extension schemas of the custom properties are merged with the one the packet describes
                        foreach (var schema in element.Elements(Rdf + "Bag").Elements(Rdf + "li"))
                        {
                            if ((string?)schema.Element(PdfASchema + "namespaceURI") is { } schemaNamespace && describedNamespaces.Contains(schemaNamespace))
                                continue;

                            schemaElements.Add(new XElement(schema));
                        }
                    }
                    else if (IsKept(element.Name))
                    {
                        keptProperties.Add(new XElement(element));
                    }
                }
            }
        }

        if (describePdfUA)
        {
            schemaElements.Add(CreateExtensionSchema(PdfUAExtensionSchema));
        }

        if (extensionSchemas is not null)
        {
            foreach (var schema in extensionSchemas)
            {
                schemaElements.Add(CreateExtensionSchema(schema));
            }
        }

        if (schemaElements.Count > 0)
        {
            // ISO 19005-2, 6.6.2.3.3: the prefixes of the extension schema container schema are required
            Declare("pdfaExtension", PdfAExtensionNamespace);
            Declare("pdfaSchema", PdfASchemaNamespace);
            Declare("pdfaProperty", PdfAPropertyNamespace);
            Declare("pdfaType", PdfATypeNamespace);
            Declare("pdfaField", PdfAFieldNamespace);
        }

        // Adds a property: the value of the information, else the one of the existing packet when it is kept. The existing
        // property is also used when it has the same value, as it can have it in other languages
        void AddInformation(PdfName key, string? value, XElement? existing, Func<string, XElement> create)
        {
            if (value is not null)
            {
                value = Sanitize(value);
                description.Add(existing is not null && XmpInformation.GetText(existing) == value ? existing : create(value));
            }
            else if (existing is not null && keepMissingInformation && !information.IsRemoved(key))
            {
                description.Add(existing);
            }
        }

        description.Add(new XElement(DublinCore + "format", "application/pdf"));
        AddInformation(PdfNames.Title, information.Title, existingInformation?.Title, value => CreateLanguageAlternative(XmpInformation.TitleName, value));
        AddInformation(PdfNames.Author, information.Author, existingInformation?.Author, value => CreateList(XmpInformation.AuthorName, [value]));
        AddInformation(PdfNames.Subject, information.Subject, existingInformation?.Subject, value => CreateLanguageAlternative(XmpInformation.SubjectName, value));
        AddInformation(PdfNames.Keywords, information.Keywords, existingInformation?.Keywords, value => new XElement(XmpInformation.KeywordsName, value));
        AddInformation(PdfNames.Producer, information.Producer, existingInformation?.Producer, value => new XElement(XmpInformation.ProducerName, value));

        if (information.Trapped is { } trapped)
        {
            description.Add(new XElement(XmpInformation.TrappedName, PdfDocumentInformation.GetTrappedName(trapped)));
        }
        else if (existingInformation?.Trapped is { } existingTrapped)
        {
            description.Add(existingTrapped);
        }

        AddInformation(PdfNames.Creator, information.Creator, existingInformation?.Creator, value => new XElement(XmpInformation.CreatorName, value));
        AddInformation(PdfNames.CreationDate, information.CreationDate is { } creationDate ? FormatDate(creationDate) : null, existingInformation?.CreationDate, value => new XElement(XmpInformation.CreationDateName, value));
        AddInformation(PdfNames.ModDate, information.ModificationDate is { } modificationDate ? FormatDate(modificationDate) : null, existingInformation?.ModificationDate, value => new XElement(XmpInformation.ModificationDateName, value));

        foreach (var property in extraProperties)
        {
            description.Add(new XElement(XNamespace.Get(property.Namespace) + property.Name, Sanitize(property.Value)));
        }

        description.Add(keptProperties);
        if (schemaElements.Count > 0)
        {
            description.Add(new XElement(PdfAExtension + "schemas", new XElement(Rdf + "Bag", schemaElements)));
        }

        var root = new XElement(
            XNamespace.Get(MetaNamespace) + "xmpmeta",
            new XAttribute(XNamespace.Xmlns + "x", MetaNamespace),
            new XElement(Rdf + "RDF", new XAttribute(XNamespace.Xmlns + "rdf", RdfNamespace), description));

        return WritePacket(root, padding);
    }

    /// <summary>Writes the packet that has a root element: the same element always gives the same bytes.</summary>
    internal static byte[] WritePacket(XElement root, int padding)
    {
        DeclarePrefixesOfXmlnsAttributes(root);
        var settings = new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            Indent = true,
            IndentChars = " ",
            NewLineChars = "\n",

            // A reader replaces the carriage returns with line feeds (XML, 2.11), unless they are character references:
            // PDF/A-1 to PDF/A-3 need the values of the document information
            NewLineHandling = NewLineHandling.Entitize,
            OmitXmlDeclaration = true,
        };

        using var output = new MemoryStream();
        output.Write("<?xpacket begin=\"\uFEFF\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?>\n"u8);
        using (var writer = XmlWriter.Create(output, settings))
        {
            root.WriteTo(writer);
        }

        output.Write("\n"u8);
        WritePadding(output, padding);
        output.Write("<?xpacket end=\"w\"?>"u8);
        return output.ToArray();
    }

    /// <summary>
    /// Declares a prefix for the attributes named <c>xmlns</c> of a namespace that has none in the new packet: the XML
    /// writer does not generate a prefix for this name, but takes the attribute for the declaration of a default namespace.
    /// </summary>
    private static void DeclarePrefixesOfXmlnsAttributes(XElement root)
    {
        foreach (var element in root.DescendantsAndSelf())
        {
            foreach (var attribute in element.Attributes().ToArray())
            {
                if (attribute.IsNamespaceDeclaration || attribute.Name.LocalName != "xmlns" || element.GetPrefixOfNamespace(attribute.Name.Namespace) is not null)
                    continue;

                var number = 1;
                string prefix;
                do
                {
                    prefix = string.Create(CultureInfo.InvariantCulture, $"ns{number}");
                    number++;
                }
                while (element.GetNamespaceOfPrefix(prefix) is not null);

                element.Add(new XAttribute(XNamespace.Xmlns + prefix, attribute.Name.NamespaceName));
            }
        }
    }

    public static string FormatDate(DateTimeOffset value) => value.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);

    /// <summary>
    /// Replaces the characters XML 1.0 does not allow (the control characters other than tab, line feed and carriage
    /// return, the lone surrogates, U+FFFE and U+FFFF) by U+FFFD, the replacement character.
    /// </summary>
    internal static string Sanitize(string value)
    {
        var index = IndexOfInvalidCharacter(value, 0);
        if (index < 0)
            return value;

        var builder = new StringBuilder(value.Length);
        var start = 0;
        while (index >= 0)
        {
            builder.Append(value, start, index - start).Append('�');
            start = index + 1;
            index = IndexOfInvalidCharacter(value, start);
        }

        builder.Append(value, start, value.Length - start);
        return builder.ToString();
    }

    private static int IndexOfInvalidCharacter(string value, int start)
    {
        for (var i = start; i < value.Length; i++)
        {
            var c = value[i];
            if (XmlConvert.IsXmlChar(c))
                continue;

            if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                i++;
                continue;
            }

            return i;
        }

        return -1;
    }

    /// <summary>Writes the padding (ISO 16684-1, 7.3.2): spaces, with a line feed every 100 bytes.</summary>
    private static void WritePadding(MemoryStream output, int padding)
    {
        for (var i = 0; i < padding; i++)
        {
            output.WriteByte(i % 100 == 99 ? (byte)'\n' : (byte)' ');
        }

        if (padding > 0)
        {
            output.WriteByte((byte)'\n');
        }
    }

    /// <summary>Gets the descriptions of a packet, except those of a packet nested in a property, which belong to the property.</summary>
    internal static IEnumerable<XElement> GetDescriptions(XDocument packet)
        => packet.Descendants(Rdf + "RDF").Elements(Rdf + "Description").Where(description => !description.Parent!.Ancestors(Rdf + "Description").Any());

    /// <summary>Reads a packet.</summary>
    /// <param name="packet">The packet.</param>
    /// <param name="ignoreWhitespace">Whether the whitespace between the elements is left out, so that the packet can be indented again.</param>
    /// <returns>The packet, or <see langword="null"/> when there is none or it is not well-formed.</returns>
    internal static XDocument? Parse(byte[]? packet, bool ignoreWhitespace = false)
    {
        if (packet is null)
            return null;

        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreWhitespace = ignoreWhitespace,
        };
        try
        {
            using var stream = new MemoryStream(packet, writable: false);
            using var reader = XmlReader.Create(stream, settings);
            var document = DepthLimitedXmlReader.Load(reader, XmpIdentification.MaxDepth);

            // The name of an element cannot have the prefix xmlns (Namespaces in XML, 3): the XML reader accepts it, but the
            // XML writer throws
            return document.Descendants().Any(element => element.Name.Namespace == XNamespace.Xmlns) ? null : document;
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private static XElement CreateExtensionSchema(XmpExtensionSchema schema)
    {
        return new XElement(
            Rdf + "li",
            new XAttribute(Rdf + "parseType", "Resource"),
            new XElement(PdfASchema + "schema", schema.Name),
            new XElement(PdfASchema + "namespaceURI", schema.NamespaceUri),
            new XElement(PdfASchema + "prefix", schema.Prefix),
            new XElement(
                PdfASchema + "property",
                new XElement(
                    Rdf + "Seq",
                    schema.Properties.Select(property => new XElement(
                        Rdf + "li",
                        new XAttribute(Rdf + "parseType", "Resource"),
                        new XElement(PdfAProperty + "name", property.Name),
                        new XElement(PdfAProperty + "valueType", property.ValueType),
                        new XElement(PdfAProperty + "category", property.Category),
                        new XElement(PdfAProperty + "description", property.Description))))));
    }

    internal static XElement CreateLanguageAlternative(XName name, string value) => new(name, new XElement(Rdf + "Alt", CreateLanguageItem("x-default", value)));

    internal static XElement CreateLanguageItem(string language, string value) => new(Rdf + "li", new XAttribute(XNamespace.Xml + "lang", language), value);

    internal static XElement CreateList(XName name, IEnumerable<string> values) => new(name, new XElement(Rdf + "Seq", values.Select(value => new XElement(Rdf + "li", value))));
}
