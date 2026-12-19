namespace Meziantou.Framework.Pdf.Signing;

/// <summary>The options of <see cref="PdfDocument.RemoveSignatures(PdfSignatureRemovalOptions?)"/>.</summary>
public sealed class PdfSignatureRemovalOptions
{
    /// <summary>
    /// Gets a value indicating whether the signed signature fields are removed with their widgets, instead of being
    /// cleared so that they can be signed again. The default is <see langword="false"/>. The signature fields that are
    /// not signed are kept either way.
    /// </summary>
    public bool RemoveFields { get; init; }

    /// <summary>
    /// Gets a value indicating whether the document time stamps (ISO 32000-2, 12.8.5) are removed too, with their fields.
    /// The default is <see langword="true"/>: a document time stamp does not cover a document changed after it.
    /// </summary>
    public bool IncludeDocumentTimestamps { get; init; } = true;

    /// <summary>
    /// Gets a value indicating whether the document security store (<c>/DSS</c>, ISO 32000-2, 12.8.4.3), the validation
    /// data of the signatures, is removed when no signature is left. The default is <see langword="true"/>.
    /// </summary>
    public bool RemoveValidationData { get; init; } = true;
}
