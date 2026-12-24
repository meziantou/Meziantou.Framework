using Meziantou.Framework.Pdf.Metadata;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf;

public sealed partial class PdfDocument
{
    /// <summary>
    /// Attaches the XML of an invoice to the document, which makes it a hybrid electronic invoice of Factur-X 1.0,
    /// ZUGFeRD 2.1 and later, or XRechnung (Factur-X 1.0 technical appendix, ZUGFeRD 2 specification): the XML is
    /// embedded as <c>factur-x.xml</c> (<c>xrechnung.xml</c> for <see cref="PdfElectronicInvoiceProfile.XRechnung"/>),
    /// with the MIME type <c>text/xml</c>, a relationship and an association with the document (<c>/AF</c> of the catalog),
    /// and the XMP metadata describes it with the properties of the <c>fx</c> schema and their PDF/A extension schema.
    /// The invoice the document already has is replaced.
    /// </summary>
    /// <param name="xml">The XML of the invoice, a cross industry invoice (UN/CEFACT CII) of the profile. The library does not check it.</param>
    /// <param name="profile">The profile of the invoice.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <returns>The embedded file.</returns>
    /// <remarks>
    /// The document must be saved as PDF/A-3: when <see cref="PdfAConformance"/> is <see cref="PdfAConformance.None"/>, it
    /// is set to the PDF/A-3 level that matches the PDF/A identification of the XMP metadata of the document (PDF/A-3b
    /// when it has none), and the save then checks the requirements of PDF/A, such as the embedded fonts. Convert a
    /// document to PDF/A (<see cref="ConvertToPdfA(PdfAConformance, PdfAConversionOptions?)"/>) before attaching the
    /// invoice: the conversion rewrites the XMP metadata.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="profile"/> is not a profile.</exception>
    /// <exception cref="ArgumentException">The relationship of <paramref name="options"/> is not <see cref="PdfAssociatedFileRelationship.Alternative"/>, <see cref="PdfAssociatedFileRelationship.Data"/> or <see cref="PdfAssociatedFileRelationship.Source"/>, or its version is empty.</exception>
    /// <exception cref="InvalidOperationException">The document claims a PDF/A level that is not PDF/A-3: in <see cref="PdfAConformance"/>, or in its XMP metadata (PDF/A-4) when <see cref="PdfAConformance"/> is <see cref="PdfAConformance.None"/>.</exception>
    public PdfEmbeddedFile AttachElectronicInvoice(ReadOnlySpan<byte> xml, PdfElectronicInvoiceProfile profile, PdfElectronicInvoiceOptions? options = null)
    {
        var conformanceLevel = ElectronicInvoiceMetadata.GetConformanceLevel(profile);
        options ??= new PdfElectronicInvoiceOptions();
        if (options.Relationship is not (PdfAssociatedFileRelationship.Alternative or PdfAssociatedFileRelationship.Data or PdfAssociatedFileRelationship.Source))
            throw new ArgumentException("The relationship of an electronic invoice must be Alternative, Data or Source", nameof(options));

        if (string.IsNullOrWhiteSpace(options.Version))
            throw new ArgumentException("The version of an electronic invoice must not be empty", nameof(options));

        PdfAConformance = GetElectronicInvoiceConformance();

        // The document has one invoice: the existing one, and any other file of the same name, are replaced
        var fileName = ElectronicInvoiceMetadata.GetFileName(profile);
        if (GetElectronicInvoice() is { } existing)
        {
            RemoveDocumentFile(existing.File);
        }

        foreach (var file in EmbeddedFiles.Where(file => string.Equals(file.Key, fileName, StringComparison.Ordinal)).ToList())
        {
            RemoveDocumentFile(file);
        }

        var embedded = EmbeddedFiles.Add(fileName, xml, new PdfEmbeddedFileOptions
        {
            Description = options.Description,
            MimeType = "text/xml",
            Relationship = options.Relationship,
            ModificationDate = options.ModificationDate,
        });

        // The properties of the fx schema replace those of ZUGFeRD 2.0 and 1.0 that the metadata may have
        XmpProperty[] properties =
        [
            new("fx", ElectronicInvoiceMetadata.FacturXNamespace, "DocumentType", ElectronicInvoiceMetadata.InvoiceDocumentType),
            new("fx", ElectronicInvoiceMetadata.FacturXNamespace, "DocumentFileName", fileName),
            new("fx", ElectronicInvoiceMetadata.FacturXNamespace, "Version", options.Version.Trim()),
            new("fx", ElectronicInvoiceMetadata.FacturXNamespace, "ConformanceLevel", conformanceLevel),
        ];
        SetXmpMetadata(XmpPacketWriter.Write(
            Information,
            properties,
            existingPacket: XmpPacketWriter.Parse(TryGetXmpMetadata()),
            replacedNamespaces: [ElectronicInvoiceMetadata.Zugferd20Namespace, ElectronicInvoiceMetadata.Zugferd10Namespace],
            extensionSchemas: [ElectronicInvoiceMetadata.FacturXSchema],
            keepMissingInformation: true));
        return embedded;
    }

    /// <summary>Attaches the XML of an invoice to the document, which makes it a hybrid electronic invoice (see <see cref="AttachElectronicInvoice(ReadOnlySpan{byte}, PdfElectronicInvoiceProfile, PdfElectronicInvoiceOptions?)"/>).</summary>
    /// <param name="xml">The stream of the XML of the invoice, read to its end.</param>
    /// <param name="profile">The profile of the invoice.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <returns>The embedded file.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="xml"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="profile"/> is not a profile.</exception>
    /// <exception cref="ArgumentException">The relationship of <paramref name="options"/> is not <see cref="PdfAssociatedFileRelationship.Alternative"/>, <see cref="PdfAssociatedFileRelationship.Data"/> or <see cref="PdfAssociatedFileRelationship.Source"/>, or its version is empty.</exception>
    /// <exception cref="InvalidOperationException">The document claims a PDF/A level that is not PDF/A-3, in <see cref="PdfAConformance"/> or in its XMP metadata (PDF/A-4).</exception>
    public PdfEmbeddedFile AttachElectronicInvoice(Stream xml, PdfElectronicInvoiceProfile profile, PdfElectronicInvoiceOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(xml);
        using var buffer = new MemoryStream();
        xml.CopyTo(buffer);
        return AttachElectronicInvoice(buffer.GetBuffer().AsSpan(0, (int)buffer.Length), profile, options);
    }

    /// <summary>
    /// Gets the XML invoice of a hybrid electronic invoice (Factur-X, ZUGFeRD 1.0 and 2, XRechnung): the embedded file
    /// the XMP metadata names (<c>DocumentFileName</c> of the <c>fx</c> schema, or of the schemas of ZUGFeRD 2.0 and 1.0),
    /// else the file of the document named <c>factur-x.xml</c>, <c>xrechnung.xml</c>, <c>zugferd-invoice.xml</c> or
    /// <c>ZUGFeRD-invoice.xml</c> (in any case), so that the documents without metadata are recognized.
    /// </summary>
    /// <returns>The invoice, or <see langword="null"/> when the document has none.</returns>
    /// <remarks>The XML comes from the document: parse it as untrusted input.</remarks>
    public PdfElectronicInvoice? GetElectronicInvoice()
    {
        var description = TryGetXmpMetadata() is { } packet ? ElectronicInvoiceMetadata.ReadXmp(packet) : null;
        var files = GetDocumentFiles();
        PdfEmbeddedFile? file = null;
        if (description?.FileName is { } declaredName)
        {
            file = FindFile(files, declaredName, StringComparison.Ordinal) ?? FindFile(files, declaredName, StringComparison.OrdinalIgnoreCase);
        }

        if (file is null)
        {
            foreach (var name in (ReadOnlySpan<string>)[ElectronicInvoiceMetadata.FacturXFileName, ElectronicInvoiceMetadata.XRechnungFileName, ElectronicInvoiceMetadata.Zugferd10FileName, ElectronicInvoiceMetadata.Zugferd20FileName])
            {
                file = FindFile(files, name, StringComparison.Ordinal);
                if (file is not null)
                    break;
            }

            file ??= files.FirstOrDefault(file => ElectronicInvoiceMetadata.GetStandardFromFileName(file.FileName) is not null);
        }

        if (file is null)
            return null;

        var standard = description?.Standard ?? ElectronicInvoiceMetadata.GetStandardFromFileName(file.FileName) ?? PdfElectronicInvoiceStandard.FacturX;
        var profile = ElectronicInvoiceMetadata.ParseConformanceLevel(description?.ConformanceLevel, standard);
        if (description?.ConformanceLevel is null && ReadGuideline(file) is { } guideline)
        {
            // Without conformance level, the XML tells its profile
            if (description is null && ElectronicInvoiceMetadata.IsZugferd10Guideline(guideline))
            {
                standard = PdfElectronicInvoiceStandard.Zugferd10;
            }

            profile = standard == PdfElectronicInvoiceStandard.Zugferd10 ? null : ElectronicInvoiceMetadata.ParseGuideline(guideline);
        }

        if (profile is null && description?.ConformanceLevel is null && standard == PdfElectronicInvoiceStandard.FacturX && string.Equals(file.FileName, ElectronicInvoiceMetadata.XRechnungFileName, StringComparison.OrdinalIgnoreCase))
        {
            profile = PdfElectronicInvoiceProfile.XRechnung;
        }

        return new PdfElectronicInvoice(file, standard, profile, description?.ConformanceLevel, description?.Version, description?.DocumentType, description is not null);
    }

    private static PdfEmbeddedFile? FindFile(List<PdfEmbeddedFile> files, string name, StringComparison comparison)
    {
        return files.FirstOrDefault(file => string.Equals(file.FileName, name, comparison)) ?? files.FirstOrDefault(file => string.Equals(file.Key, name, comparison));
    }

    private static string? ReadGuideline(PdfEmbeddedFile file)
    {
        try
        {
            return ElectronicInvoiceMetadata.ReadGuideline(file.GetData());
        }
        catch (PdfException)
        {
            return null;
        }
    }

    /// <summary>Gets the files of the document: the files of the name tree, then the files associated with the document (<c>/AF</c> of the catalog) that the name tree does not list.</summary>
    private List<PdfEmbeddedFile> GetDocumentFiles()
    {
        var files = EmbeddedFiles.ToList();
        if (Catalog.Get<PdfArray>(PdfEmbeddedFile.AFName) is { } associated)
        {
            foreach (var value in associated)
            {
                if (PdfReference.ResolveIfReference(value) is PdfDictionary dictionary && !files.Any(file => ReferenceEquals(file.Dictionary, dictionary)))
                {
                    files.Add(new PdfEmbeddedFile(this, dictionary, value as PdfReference, key: null));
                }
            }
        }

        return files;
    }

    /// <summary>Removes a file from the name tree and from the files associated with the document.</summary>
    private void RemoveDocumentFile(PdfEmbeddedFile file)
    {
        if (EmbeddedFiles.Remove(file) || Catalog.Get<PdfArray>(PdfEmbeddedFile.AFName) is not { } associated)
            return;

        for (var i = associated.Count - 1; i >= 0; i--)
        {
            if (ReferenceEquals(PdfReference.ResolveIfReference(associated[i]), file.Dictionary))
            {
                associated.RemoveAt(i);
            }
        }

        if (associated.Count == 0)
        {
            Catalog.Remove(PdfEmbeddedFile.AFName);
        }
    }

    /// <summary>Gets the PDF/A-3 level the document is saved with when it carries an invoice.</summary>
    private PdfAConformance GetElectronicInvoiceConformance()
    {
        switch (PdfAConformance)
        {
            case PdfAConformance.PdfA3B or PdfAConformance.PdfA3U or PdfAConformance.PdfA3A:
                return PdfAConformance;

            case PdfAConformance.None:
                // A document read from a PDF/A file keeps the level of conformance it claims
                var (part, conformance) = TryGetXmpMetadata() is { } packet ? XmpIdentification.ReadPdfAIdentification(packet) : (null, null);
                return part switch
                {
                    null or 1 or 2 or 3 when string.Equals(conformance, "A", StringComparison.OrdinalIgnoreCase) => PdfAConformance.PdfA3A,
                    null or 1 or 2 or 3 when string.Equals(conformance, "U", StringComparison.OrdinalIgnoreCase) => PdfAConformance.PdfA3U,
                    null or 1 or 2 or 3 => PdfAConformance.PdfA3B,
                    _ => throw new InvalidOperationException($"An electronic invoice is a PDF/A-3 document: the XMP metadata of the document claims PDF/A-{part} (set PdfAConformance to PdfA3B, PdfA3U or PdfA3A to change the level)"),
                };

            default:
                throw new InvalidOperationException($"An electronic invoice is a PDF/A-3 document: the document is saved as {PdfAConformance} (set PdfAConformance to PdfA3B, PdfA3U or PdfA3A)");
        }
    }
}
