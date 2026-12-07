namespace Meziantou.Framework.Pdf;

/// <summary>The options of <see cref="PdfDocument.AttachElectronicInvoice(ReadOnlySpan{byte}, PdfElectronicInvoiceProfile, PdfElectronicInvoiceOptions?)"/>.</summary>
public sealed class PdfElectronicInvoiceOptions
{
    /// <summary>
    /// Gets how the XML file relates to the content of the document (<c>/AFRelationship</c>): <see cref="PdfAssociatedFileRelationship.Alternative"/>
    /// (the default), <see cref="PdfAssociatedFileRelationship.Data"/> or <see cref="PdfAssociatedFileRelationship.Source"/>, the values Factur-X allows.
    /// </summary>
    public PdfAssociatedFileRelationship Relationship { get; init; } = PdfAssociatedFileRelationship.Alternative;

    /// <summary>Gets the version of the specification the XML file follows (<c>fx:Version</c> of the XMP metadata). The default is <c>1.0</c>.</summary>
    public string Version { get; init; } = "1.0";

    /// <summary>Gets the description of the XML file (<c>/Desc</c>), or <see langword="null"/> to leave it out.</summary>
    public string? Description { get; init; }

    /// <summary>Gets the date the XML file was last modified (<c>/Params /ModDate</c>), or <see langword="null"/> to leave it out.</summary>
    public DateTimeOffset? ModificationDate { get; init; }
}
