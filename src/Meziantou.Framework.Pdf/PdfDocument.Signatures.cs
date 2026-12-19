using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Signing;

namespace Meziantou.Framework.Pdf;

public sealed partial class PdfDocument
{
    /// <summary>
    /// Removes the signatures of the document: the signed signature fields are cleared (or removed with
    /// <see cref="PdfSignatureRemovalOptions.RemoveFields"/>), the document time stamps are removed, and so are the
    /// certification of the document (<c>/Perms</c>), the usage rights signature, and the document security store
    /// (<c>/DSS</c>) when no signature is left. The signature flags of the form (<c>/SigFlags</c>) are recomputed.
    /// </summary>
    /// <param name="options">The options; <see langword="null"/> for the default options.</param>
    /// <returns>The fields removed and cleared.</returns>
    /// <remarks>
    /// Save the document with <see cref="Save(Stream, PdfSaveOptions?)"/>: it writes the objects the document uses only.
    /// <see cref="SaveIncremental(Stream, PdfSaveOptions?)"/> appends a revision to the original file, which keeps the signed revisions,
    /// and their signatures, in the file.
    /// </remarks>
    public PdfSignatureRemovalResult RemoveSignatures(PdfSignatureRemovalOptions? options = null)
    {
        options ??= new PdfSignatureRemovalOptions();
        var removed = new List<string>();
        var cleared = new List<string>();
        var removedCertification = PdfSignatureFields.GetDocumentCertificationLevel(this) is not null;
        foreach (var field in Form.GetFields().OfType<PdfSignatureField>().ToList())
        {
            if (field.GetSignatureDictionary() is not { } signature)
                continue;

            if (PdfSignatureFields.IsDocumentTimestamp(signature))
            {
                if (!options.IncludeDocumentTimestamps)
                    continue;

                Form.RemoveField(field);
                removed.Add(field.FullName);
            }
            else if (options.RemoveFields)
            {
                Form.RemoveField(field);
                removed.Add(field.FullName);
            }
            else
            {
                field.ClearSignature();
                cleared.Add(field.FullName);
            }
        }

        // The signatures of the fields the form does not see as terminal signature fields, such as a widget with a value
        foreach (var entry in PdfSignatureFields.GetFields(this))
        {
            if (entry.Type != "Sig" || entry.Field.GetResolved(PdfSignatureFields.ValueName) is not PdfDictionary signature || (!options.IncludeDocumentTimestamps && PdfSignatureFields.IsDocumentTimestamp(signature)))
                continue;

            entry.Field.Remove(PdfSignatureFields.ValueName);
            Form.RemoveSignatureReferences(signature);
            if (!cleared.Contains(entry.Name, StringComparer.Ordinal) && !removed.Contains(entry.Name, StringComparer.Ordinal))
            {
                cleared.Add(entry.Name);
            }
        }

        // The usage rights signature (12.8.2.3) is not in a field
        if (Catalog.GetResolved(PdfSignatureFields.PermsName) is PdfDictionary permissions)
        {
            permissions.Remove(PdfInteractiveForm.UsageRightsName);
            permissions.Remove(PdfSignatureFields.DocMdpName);
            if (permissions.Count == 0)
            {
                Catalog.Remove(PdfSignatureFields.PermsName);
            }
        }

        var hasSignatures = PdfSignatureFields.GetFields(this).Exists(entry => entry.Type == "Sig" && entry.Field.GetResolved(PdfSignatureFields.ValueName) is PdfDictionary);
        var removedValidationData = false;
        if (options.RemoveValidationData && !hasSignatures && Catalog.ContainsKey(PdfSignatureFields.DssName))
        {
            Catalog.Remove(PdfSignatureFields.DssName);
            removedValidationData = true;
        }

        Form.UpdateSignatureFlags();
        removedCertification &= PdfSignatureFields.GetDocumentCertificationLevel(this) is null;
        var warnings = new List<string>();
        if (removed.Count > 0 || cleared.Count > 0)
        {
            warnings.Add("The signatures are still in the original revisions of the file: save the document with Save, not SaveIncremental, to remove them from the file");
        }

        return new PdfSignatureRemovalResult(removed, cleared, removedCertification, removedValidationData, warnings);
    }
}
