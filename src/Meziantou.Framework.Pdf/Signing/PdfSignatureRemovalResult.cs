namespace Meziantou.Framework.Pdf.Signing;

/// <summary>The signatures <see cref="PdfDocument.RemoveSignatures(PdfSignatureRemovalOptions?)"/> removed.</summary>
public sealed class PdfSignatureRemovalResult
{
    internal PdfSignatureRemovalResult(IReadOnlyList<string> removedFields, IReadOnlyList<string> clearedFields, bool removedCertification, bool removedValidationData, IReadOnlyList<string> warnings)
    {
        RemovedFields = removedFields;
        ClearedFields = clearedFields;
        RemovedCertification = removedCertification;
        RemovedValidationData = removedValidationData;
        Warnings = warnings;
    }

    /// <summary>Gets the fully qualified names of the signature fields removed: the document time stamps, and the signed fields with <see cref="PdfSignatureRemovalOptions.RemoveFields"/>.</summary>
    public IReadOnlyList<string> RemovedFields { get; }

    /// <summary>Gets the fully qualified names of the signature fields cleared: they are kept, without signature, and can be signed again.</summary>
    public IReadOnlyList<string> ClearedFields { get; }

    /// <summary>Gets a value indicating whether the document was certified, and its certification (<c>/Perms</c>, DocMDP) was removed.</summary>
    public bool RemovedCertification { get; }

    /// <summary>Gets a value indicating whether the document security store (<c>/DSS</c>) was removed.</summary>
    public bool RemovedValidationData { get; }

    /// <summary>Gets the warnings of the removal, such as the revisions a save would keep.</summary>
    public IReadOnlyList<string> Warnings { get; }
}
