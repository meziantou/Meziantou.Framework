using System.Xml;
using System.Xml.Linq;

namespace Meziantou.Framework.Pdf.Metadata;

/// <summary>
/// The names and the XMP schema of the hybrid electronic invoices: Factur-X 1.0 and ZUGFeRD 2.1 and later (one
/// specification, the <c>fx</c> schema), ZUGFeRD 2.0 and ZUGFeRD 1.0, which the reader also recognizes.
/// </summary>
internal static class ElectronicInvoiceMetadata
{
    public const string FacturXNamespace = "urn:factur-x:pdfa:CrossIndustryDocument:invoice:1p0#";
    public const string Zugferd20Namespace = "urn:zugferd:pdfa:CrossIndustryDocument:invoice:2p0#";
    public const string Zugferd10Namespace = "urn:ferd:pdfa:CrossIndustryDocument:invoice:1p0#";

    public const string FacturXFileName = "factur-x.xml";
    public const string XRechnungFileName = "xrechnung.xml";
    public const string Zugferd20FileName = "zugferd-invoice.xml";
    public const string Zugferd10FileName = "ZUGFeRD-invoice.xml";

    public const string InvoiceDocumentType = "INVOICE";

    /// <summary>The extension schema of the <c>fx</c> properties: PDF/A-3 only knows the schemas of XMP 2005 (ISO 19005-3, 6.6.2.3).</summary>
    public static XmpExtensionSchema FacturXSchema { get; } = new(
        "Factur-X PDFA Extension Schema",
        FacturXNamespace,
        "fx",
        [
            new XmpExtensionProperty("DocumentFileName", "Text", "external", "The name of the embedded XML document"),
            new XmpExtensionProperty("DocumentType", "Text", "external", "The type of the hybrid document in capital letters, e.g. INVOICE or ORDER"),
            new XmpExtensionProperty("Version", "Text", "external", "The actual version of the standard applying to the embedded XML document"),
            new XmpExtensionProperty("ConformanceLevel", "Text", "external", "The conformance level of the embedded XML document"),
        ]);

    /// <summary>Gets the value of <c>fx:ConformanceLevel</c> of a profile.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="profile"/> is not a profile.</exception>
    public static string GetConformanceLevel(PdfElectronicInvoiceProfile profile) => profile switch
    {
        PdfElectronicInvoiceProfile.Minimum => "MINIMUM",
        PdfElectronicInvoiceProfile.BasicWL => "BASIC WL",
        PdfElectronicInvoiceProfile.Basic => "BASIC",
        PdfElectronicInvoiceProfile.EN16931 => "EN 16931",
        PdfElectronicInvoiceProfile.Extended => "EXTENDED",
        PdfElectronicInvoiceProfile.XRechnung => "XRECHNUNG",
        _ => throw new ArgumentOutOfRangeException(nameof(profile), profile, "The profile is not valid"),
    };

    /// <summary>Gets the name of the XML file of a profile: <c>xrechnung.xml</c> for XRechnung, <c>factur-x.xml</c> otherwise.</summary>
    public static string GetFileName(PdfElectronicInvoiceProfile profile) => profile == PdfElectronicInvoiceProfile.XRechnung ? XRechnungFileName : FacturXFileName;

    /// <summary>Gets the profile of a conformance level, tolerant of the spellings seen in the files (<c>BASIC-WL</c>, <c>EN16931</c>, <c>COMFORT</c>).</summary>
    public static PdfElectronicInvoiceProfile? ParseConformanceLevel(string? level, PdfElectronicInvoiceStandard standard)
    {
        // The profiles of ZUGFeRD 1.0 have the names of others but not their content
        if (level is null || standard == PdfElectronicInvoiceStandard.Zugferd10)
            return null;

        Span<char> buffer = stackalloc char[16];
        var length = 0;
        foreach (var c in level)
        {
            if (c is ' ' or '-' or '_' or '\t' or '\r' or '\n')
                continue;

            if (length == buffer.Length)
                return null;

            buffer[length++] = c;
        }

        var normalized = buffer[..length];
        if (normalized.Equals("MINIMUM", StringComparison.OrdinalIgnoreCase))
            return PdfElectronicInvoiceProfile.Minimum;

        if (normalized.Equals("BASICWL", StringComparison.OrdinalIgnoreCase))
            return PdfElectronicInvoiceProfile.BasicWL;

        if (normalized.Equals("BASIC", StringComparison.OrdinalIgnoreCase))
            return PdfElectronicInvoiceProfile.Basic;

        if (normalized.Equals("EN16931", StringComparison.OrdinalIgnoreCase) || normalized.Equals("COMFORT", StringComparison.OrdinalIgnoreCase))
            return PdfElectronicInvoiceProfile.EN16931;

        if (normalized.Equals("EXTENDED", StringComparison.OrdinalIgnoreCase))
            return PdfElectronicInvoiceProfile.Extended;

        if (normalized.Equals("XRECHNUNG", StringComparison.OrdinalIgnoreCase))
            return PdfElectronicInvoiceProfile.XRechnung;

        return null;
    }

    /// <summary>Gets the profile of the identifier of the guideline of an XML invoice (<c>GuidelineSpecifiedDocumentContextParameter/ID</c>), such as <c>urn:factur-x.eu:1p0:minimum</c>.</summary>
    public static PdfElectronicInvoiceProfile? ParseGuideline(string guideline)
    {
        if (IsZugferd10Guideline(guideline))
            return null;

        if (guideline.Contains("xrechnung", StringComparison.OrdinalIgnoreCase))
            return PdfElectronicInvoiceProfile.XRechnung;

        if (guideline.EndsWith(":minimum", StringComparison.OrdinalIgnoreCase))
            return PdfElectronicInvoiceProfile.Minimum;

        if (guideline.EndsWith(":basicwl", StringComparison.OrdinalIgnoreCase))
            return PdfElectronicInvoiceProfile.BasicWL;

        if (guideline.EndsWith(":basic", StringComparison.OrdinalIgnoreCase))
            return PdfElectronicInvoiceProfile.Basic;

        if (guideline.EndsWith(":extended", StringComparison.OrdinalIgnoreCase))
            return PdfElectronicInvoiceProfile.Extended;

        if (guideline.Equals("urn:cen.eu:en16931:2017", StringComparison.OrdinalIgnoreCase) || guideline.EndsWith(":en16931", StringComparison.OrdinalIgnoreCase))
            return PdfElectronicInvoiceProfile.EN16931;

        return null;
    }

    /// <summary>Gets a value indicating whether a guideline is one of ZUGFeRD 1.0, such as <c>urn:ferd:CrossIndustryDocument:invoice:1p0:basic</c>.</summary>
    public static bool IsZugferd10Guideline(string guideline) => guideline.StartsWith("urn:ferd:", StringComparison.OrdinalIgnoreCase);

    /// <summary>Gets the specification of a namespace of the XMP metadata, with or without its final <c>#</c>.</summary>
    public static PdfElectronicInvoiceStandard? GetStandard(string ns)
    {
        var value = ns.AsSpan().Trim().TrimEnd('#');
        if (value.Equals(FacturXNamespace.AsSpan().TrimEnd('#'), StringComparison.OrdinalIgnoreCase))
            return PdfElectronicInvoiceStandard.FacturX;

        if (value.Equals(Zugferd20Namespace.AsSpan().TrimEnd('#'), StringComparison.OrdinalIgnoreCase))
            return PdfElectronicInvoiceStandard.Zugferd20;

        if (value.Equals(Zugferd10Namespace.AsSpan().TrimEnd('#'), StringComparison.OrdinalIgnoreCase))
            return PdfElectronicInvoiceStandard.Zugferd10;

        return null;
    }

    /// <summary>Gets the specification of the name of an XML file, or <see langword="null"/> when it is not the name of an invoice.</summary>
    public static PdfElectronicInvoiceStandard? GetStandardFromFileName(string fileName)
    {
        if (string.Equals(fileName, Zugferd10FileName, StringComparison.Ordinal))
            return PdfElectronicInvoiceStandard.Zugferd10;

        if (string.Equals(fileName, FacturXFileName, StringComparison.OrdinalIgnoreCase) || string.Equals(fileName, XRechnungFileName, StringComparison.OrdinalIgnoreCase))
            return PdfElectronicInvoiceStandard.FacturX;

        if (string.Equals(fileName, Zugferd20FileName, StringComparison.OrdinalIgnoreCase))
            return PdfElectronicInvoiceStandard.Zugferd20;

        return null;
    }

    /// <summary>
    /// Reads the description of the invoice of an XMP packet: the properties of the Factur-X schema, else of ZUGFeRD 2.0,
    /// else of ZUGFeRD 1.0, as attributes of <c>rdf:Description</c> (the abbreviated form) or as elements.
    /// </summary>
    /// <returns>The description, or <see langword="null"/> when the packet has no property of these schemas or is not well-formed.</returns>
    public static XmpInvoiceDescription? ReadXmp(byte[] packet)
    {
        XDocument document;
        try
        {
            using var stream = new MemoryStream(packet, writable: false);
            using var reader = XmlReader.Create(stream, CreateReaderSettings());
            document = DepthLimitedXmlReader.Load(reader, XmpIdentification.MaxDepth);
        }
        catch (XmlException)
        {
            return null;
        }

        var found = new Dictionary<PdfElectronicInvoiceStandard, Dictionary<string, string>>();
        void Add(PdfElectronicInvoiceStandard standard, string name, string value)
        {
            if (!found.TryGetValue(standard, out var properties))
            {
                properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                found.Add(standard, properties);
            }

            var trimmed = value.Trim();
            if (trimmed.Length > 0)
            {
                properties.TryAdd(name, trimmed);
            }
        }

        foreach (var element in document.Descendants())
        {
            // The properties are simple: their value is their own text. The text of their descendants would be read again for
            // each level of nested elements
            if (element.Name.Namespace != XNamespace.None && GetStandard(element.Name.NamespaceName) is { } elementStandard)
            {
                Add(elementStandard, element.Name.LocalName, string.Concat(element.Nodes().OfType<XText>().Select(text => text.Value)));
            }

            foreach (var attribute in element.Attributes())
            {
                if (!attribute.IsNamespaceDeclaration && attribute.Name.Namespace != XNamespace.None && GetStandard(attribute.Name.NamespaceName) is { } attributeStandard)
                {
                    Add(attributeStandard, attribute.Name.LocalName, attribute.Value);
                }
            }
        }

        foreach (var standard in (ReadOnlySpan<PdfElectronicInvoiceStandard>)[PdfElectronicInvoiceStandard.FacturX, PdfElectronicInvoiceStandard.Zugferd20, PdfElectronicInvoiceStandard.Zugferd10])
        {
            if (found.TryGetValue(standard, out var properties))
            {
                return new XmpInvoiceDescription(
                    standard,
                    properties.GetValueOrDefault("DocumentType"),
                    properties.GetValueOrDefault("DocumentFileName"),
                    properties.GetValueOrDefault("Version"),
                    properties.GetValueOrDefault("ConformanceLevel"));
            }
        }

        return null;
    }

    /// <summary>Reads the identifier of the guideline of an XML invoice (<c>GuidelineSpecifiedDocumentContextParameter/ID</c> of the cross industry invoice).</summary>
    /// <returns>The identifier, or <see langword="null"/> when the XML has none or is not well-formed.</returns>
    public static string? ReadGuideline(byte[] xml)
    {
        try
        {
            using var stream = new MemoryStream(xml, writable: false);
            using var reader = XmlReader.Create(stream, CreateReaderSettings());
            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element || reader.LocalName != "GuidelineSpecifiedDocumentContextParameter" || reader.IsEmptyElement)
                    continue;

                var depth = reader.Depth;
                while (reader.Read() && reader.Depth > depth)
                {
                    if (reader.NodeType == XmlNodeType.Element && reader.Depth == depth + 1 && reader.LocalName == "ID")
                    {
                        var value = reader.ReadElementContentAsString().Trim();
                        return value.Length > 0 ? value : null;
                    }
                }

                return null;
            }
        }
        catch (XmlException)
        {
        }

        return null;
    }

    private static XmlReaderSettings CreateReaderSettings() => new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
    };
}
