using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf;

/// <summary>A signature field (ISO 32000-2, 12.7.5.5). Its signature is read and verified with <see cref="Signing.PdfSignatureVerifier"/>.</summary>
public sealed class PdfSignatureField : PdfFormField
{
    private const int MaxDepth = 32;

    internal PdfSignatureField(PdfInteractiveForm form, PdfDictionary dictionary, PdfReference? reference, PdfFormField? parent)
        : base(form, dictionary, reference, parent)
    {
    }

    /// <summary>Gets a value indicating whether the field is signed: its value is a signature dictionary.</summary>
    public bool IsSigned => GetInherited(VName) is PdfDictionary;

    /// <summary>Gets <see langword="null"/>: the value of a signature field is its signature dictionary.</summary>
    /// <exception cref="NotSupportedException">The value is set.</exception>
    public override string? Value
    {
        get => null;
        set => throw new NotSupportedException("The value of a signature field is set by signing the document");
    }

    /// <summary>
    /// Removes the signature of the field, so that it can be signed again: its value (<c>/V</c>) is removed, its widgets
    /// get an appearance that shows their background and border only, the certification of the document is removed when
    /// it is this signature (<c>/Perms</c>), and the signature flags of the form (<c>/SigFlags</c>) are recomputed.
    /// </summary>
    /// <remarks>
    /// When the field inherits its value from a parent field, the value of the parent is removed: the other fields that
    /// inherit it are cleared too. The lock of the field (<c>/Lock</c>) and its seed values (<c>/SV</c>) are kept: they
    /// apply to the next signature.
    /// Save the document with <see cref="PdfDocument.Save(Stream, PdfSaveOptions?)"/>: an incremental save keeps the signed
    /// revision in the file. <see cref="PdfDocument.RemoveSignatures"/> removes every signature of a document.
    /// </remarks>
    public void ClearSignature() => ClearSignature(updateSignatureFlags: true);

    /// <summary>Removes the signature of the field; returns the fields that lost it, this one and those that inherited it from the same ancestor.</summary>
    internal List<PdfSignatureField> ClearSignature(bool updateSignatureFlags)
    {
        // The value is the one of the field, or of the ancestor it inherits it from: its parent fields, or the /Parent
        // chain of its dictionary. An ancestor can have another value, which the field inherits once the first is removed
        var signatures = new List<PdfDictionary>();
        var affected = new List<PdfSignatureField> { this };
        for (var i = 0; i < MaxDepth && GetSignatureDictionary() is { } signature; i++)
        {
            signatures.Add(signature);

            // The value of an ancestor: the other fields that inherit it lose it too, and their widgets must not show it
            if (!ReferenceEquals(Dictionary.GetResolved(VName), signature))
            {
                foreach (var field in Form.GetFields())
                {
                    if (field is PdfSignatureField other && !affected.Exists(item => ReferenceEquals(item.Dictionary, other.Dictionary)) && ReferenceEquals(other.GetSignatureDictionary(), signature))
                    {
                        affected.Add(other);
                    }
                }
            }

            for (var (node, depth) = ((PdfFormField?)this, 0); node is not null && depth < MaxDepth; (node, depth) = (node.Parent, depth + 1))
            {
                RemoveValue(node.Dictionary, signature);
            }

            for (var (ancestor, depth) = (Dictionary.Get<PdfDictionary>(PdfNames.Parent), 0); ancestor is not null && depth < MaxDepth; (ancestor, depth) = (ancestor.Get<PdfDictionary>(PdfNames.Parent), depth + 1))
            {
                RemoveValue(ancestor, signature);
            }
        }

        if (signatures.Count == 0)
            return [];

        foreach (var field in affected)
        {
            foreach (var (widget, _) in field.GetWidgetDictionaries())
            {
                PdfFieldAppearance.WriteEmptyAppearance(Form.Document, widget);
            }
        }

        foreach (var signature in signatures)
        {
            Form.RemoveSignatureReferences(signature);
        }

        if (updateSignatureFlags)
        {
            Form.UpdateSignatureFlags();
        }

        return affected;

        static void RemoveValue(PdfDictionary dictionary, PdfDictionary signature)
        {
            if (ReferenceEquals(dictionary.GetResolved(VName), signature))
            {
                dictionary.Remove(VName);
            }
        }
    }

    /// <summary>Gets the signature dictionary of the field, or <see langword="null"/> when it is not signed.</summary>
    internal PdfDictionary? GetSignatureDictionary() => GetInherited(VName) as PdfDictionary;
}
