namespace Meziantou.Framework.Pdf;

/// <summary>
/// The XML invoice of a hybrid electronic invoice (Factur-X, ZUGFeRD, XRechnung): a PDF/A-3 document that people read and
/// that carries the invoice as structured data, returned by <see cref="PdfDocument.GetElectronicInvoice"/>.
/// </summary>
public sealed class PdfElectronicInvoice
{
    internal PdfElectronicInvoice(PdfEmbeddedFile file, PdfElectronicInvoiceStandard standard, PdfElectronicInvoiceProfile? profile, string? conformanceLevel, string? version, string? documentType, bool isDeclaredInMetadata)
    {
        File = file;
        Standard = standard;
        Profile = profile;
        ConformanceLevel = conformanceLevel;
        Version = version;
        DocumentType = documentType;
        IsDeclaredInMetadata = isDeclaredInMetadata;
    }

    /// <summary>Gets the embedded file that holds the XML invoice.</summary>
    public PdfEmbeddedFile File { get; }

    /// <summary>Gets the name of the XML file, such as <c>factur-x.xml</c>.</summary>
    public string FileName => File.FileName;

    /// <summary>Gets how the XML file relates to the content of the document (<c>/AFRelationship</c>).</summary>
    public PdfAssociatedFileRelationship Relationship => File.Relationship;

    /// <summary>Gets the specification the invoice follows: from the schema of the XMP metadata, or from the name of the file when the metadata does not describe the invoice.</summary>
    public PdfElectronicInvoiceStandard Standard { get; }

    /// <summary>
    /// Gets the profile of the invoice: from the conformance level of the XMP metadata, or from the guideline the XML
    /// declares (<c>GuidelineSpecifiedDocumentContextParameter</c>) when the metadata gives none; <see langword="null"/>
    /// when it is not known, and for the profiles of ZUGFeRD 1.0.
    /// </summary>
    public PdfElectronicInvoiceProfile? Profile { get; }

    /// <summary>Gets the conformance level of the XMP metadata as it is written, such as <c>EN 16931</c> (<c>fx:ConformanceLevel</c>), or <see langword="null"/> when the metadata gives none.</summary>
    public string? ConformanceLevel { get; }

    /// <summary>Gets the version of the specification of the XMP metadata, such as <c>1.0</c> (<c>fx:Version</c>), or <see langword="null"/> when the metadata gives none.</summary>
    public string? Version { get; }

    /// <summary>Gets the type of the document of the XMP metadata, such as <c>INVOICE</c> (<c>fx:DocumentType</c>), or <see langword="null"/> when the metadata gives none.</summary>
    public string? DocumentType { get; }

    /// <summary>Gets a value indicating whether the XMP metadata of the document describes the invoice; <see langword="false"/> when the invoice was found from the name of its file only.</summary>
    public bool IsDeclaredInMetadata { get; }

    /// <summary>Gets the content of the XML file.</summary>
    /// <returns>The bytes of the XML invoice.</returns>
    /// <exception cref="InvalidPdfContentException">The file specification has no embedded file stream, or the stream cannot be decoded.</exception>
    /// <exception cref="PdfResourceLimitException">The decoded file exceeds <see cref="PdfReadOptions.MaxDecodedStreamLength"/>.</exception>
    /// <remarks>The content comes from the document: parse it as untrusted input, without resolving its external entities or DTD.</remarks>
    public byte[] GetData() => File.GetData();
}
