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

        // The signature flags are recomputed once, at the end
        var fieldsToRemove = new List<PdfFormField>();
        foreach (var field in Form.GetFields().OfType<PdfSignatureField>().ToList())
        {
            if (field.GetSignatureDictionary() is not { } signature)
                continue;

            if (PdfSignatureFields.IsDocumentTimestamp(signature) ? options.IncludeDocumentTimestamps : options.RemoveFields)
            {
                fieldsToRemove.Add(field);
                removed.Add(field.FullName);
            }
            else if (!PdfSignatureFields.IsDocumentTimestamp(signature))
            {
                foreach (var affected in field.ClearSignature(updateSignatureFlags: false))
                {
                    AddName(cleared, affected.FullName);
                }
            }
        }

        Form.RemoveFields(fieldsToRemove, updateSignatureFlags: false);

        // The signatures of the fields the form does not see as terminal signature fields: a parent field, or a widget
        // with a value. They are cleared or removed as the others
        Dictionary<PdfDictionary, PdfFormField>? fieldsByDictionary = null;
        fieldsToRemove.Clear();
        foreach (var entry in PdfSignatureFields.GetFields(this))
        {
            if (entry.Type != "Sig" || entry.Field.GetResolved(PdfSignatureFields.ValueName) is not PdfDictionary signature)
                continue;

            var isDocumentTimestamp = PdfSignatureFields.IsDocumentTimestamp(signature);
            if (isDocumentTimestamp && !options.IncludeDocumentTimestamps)
                continue;

            fieldsByDictionary ??= Form.GetFieldsByDictionary();
            var field = fieldsByDictionary.GetValueOrDefault(entry.Field);

            // A widget with a value is removed with the field it belongs to
            var owner = field ?? (entry.Field.Get<PdfDictionary>(PdfNames.Parent) is { } parent ? fieldsByDictionary.GetValueOrDefault(parent) : null);
            if (owner is not null && (isDocumentTimestamp || options.RemoveFields))
            {
                fieldsToRemove.Add(owner);
                Form.RemoveSignatureReferences(signature);
                AddName(removed, entry.Name);
                continue;
            }

            entry.Field.Remove(PdfSignatureFields.ValueName);
            Form.RemoveSignatureReferences(signature);
            if (field is not null)
            {
                ClearAppearances(field);
            }
            else if (entry.Field.GetName(PdfNames.Subtype)?.Value == "Widget")
            {
                PdfFieldAppearance.WriteEmptyAppearance(this, entry.Field);
            }

            AddName(cleared, entry.Name);
        }

        Form.RemoveFields(fieldsToRemove, updateSignatureFlags: false);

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

        static void AddName(List<string> names, string name)
        {
            if (!names.Contains(name, StringComparer.Ordinal))
            {
                names.Add(name);
            }
        }

        // The widgets of a field and of its descendants that do not have a value of their own
        void ClearAppearances(PdfFormField field)
        {
            var pending = new Stack<(PdfFormField Field, int Depth)>();
            pending.Push((field, 0));
            var visited = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
            var visitedKids = new HashSet<PdfArray>(ReferenceEqualityComparer.Instance);
            while (pending.TryPop(out var item))
            {
                if (!visited.Add(item.Field.Dictionary) || item.Depth > 32)
                    continue;

                if (item.Depth > 0 && item.Field.Dictionary.ContainsKey(PdfSignatureFields.ValueName))
                    continue;

                var isNewKids = item.Field.TryEnterKids(visitedKids);
                foreach (var (widget, _) in item.Field.GetWidgetDictionaries(includeKids: isNewKids))
                {
                    PdfFieldAppearance.WriteEmptyAppearance(this, widget);
                }

                if (!isNewKids)
                    continue;

                foreach (var child in item.Field.Children)
                {
                    pending.Push((child, item.Depth + 1));
                }
            }
        }
    }
}
