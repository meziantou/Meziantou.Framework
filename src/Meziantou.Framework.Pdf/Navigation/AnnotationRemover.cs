using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf;

/// <summary>
/// Removes annotations from a page and the references that would keep them in a saved file (ISO 32000-2, 12.5): the
/// widgets from their fields, the pop-ups of the removed annotations, the <c>/IRT</c> and <c>/Popup</c> entries of the
/// other annotations, and the object references of the structure tree (14.7.5.3).
/// </summary>
internal static class AnnotationRemover
{
    private static readonly PdfName ObjrName = PdfName.Create("OBJR");
    private static readonly PdfName ObjName = PdfName.Create("Obj");

    /// <summary>Removes annotations, and the pop-up annotations whose parent is removed.</summary>
    /// <param name="page">The page.</param>
    /// <param name="annotations">The annotations.</param>
    /// <param name="redactFields">Whether the values of the fields removed with their widgets must not stay in the document: see <see cref="PdfInteractiveForm.RedactFields"/>.</param>
    public static void Remove(PdfPage page, IEnumerable<(PdfObject Item, PdfDictionary Dictionary)> annotations, bool redactFields = false)
    {
        var removed = RemoveFromPage(page, annotations, removeFields: true, redactFields);
        RemoveObjectReferences(page.Document, removed);
    }

    /// <summary>Removes the widgets of the pages of a document. The caller removes their fields.</summary>
    public static void RemoveWidgets(PdfDocument document, IEnumerable<KeyValuePair<PdfPage, List<(PdfObject Item, PdfDictionary Dictionary)>>> widgets)
    {
        var removed = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        foreach (var (page, list) in widgets)
        {
            removed.UnionWith(RemoveFromPage(page, list, removeFields: false, redactFields: false));
        }

        RemoveObjectReferences(document, removed);
    }

    /// <summary>Gets the annotation a pop-up annotation shows the text of (12.5.6.14), or <see langword="null"/> when the annotation is not a pop-up.</summary>
    public static PdfDictionary? GetPopupParent(PdfDictionary annotation) => annotation.GetName(PdfNames.Subtype) == AnnotationNames.PopupSubtype ? annotation.GetResolved(PdfNames.Parent) as PdfDictionary : null;

    /// <summary>Removes annotations, and the pop-up annotations whose parent is removed, but not their references in the structure tree.</summary>
    /// <returns>The annotations removed.</returns>
    public static HashSet<PdfDictionary> RemoveFromPage(PdfPage page, IEnumerable<(PdfObject Item, PdfDictionary Dictionary)> annotations, bool removeFields, bool redactFields)
    {
        var removed = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        if (page.Dictionary.Get<PdfArray>(PdfNames.Annots) is not { } array)
            return removed;

        var list = new List<(PdfObject Item, PdfDictionary Dictionary)>();
        foreach (var annotation in annotations)
        {
            if (removed.Add(annotation.Dictionary))
            {
                list.Add(annotation);
            }
        }

        if (list.Count == 0)
            return removed;

        // The pop-up annotation of a removed annotation shows its text (12.5.6.14)
        for (var i = 0; i < array.Count; i++)
        {
            if (array.GetResolved(i) is PdfDictionary annotation && !removed.Contains(annotation) && GetPopupParent(annotation) is { } parent && removed.Contains(parent))
            {
                list.Add((array[i], annotation));
                removed.Add(annotation);
            }
        }

        if (removeFields)
        {
            var fields = PdfInteractiveForm.RemoveWidgets(page.Document, list.Where(item => item.Dictionary.GetName(PdfNames.Subtype) == PdfFormField.WidgetName));
            if (redactFields)
            {
                PdfInteractiveForm.RedactFields(page.Document, fields);
            }
        }

        for (var i = array.Count - 1; i >= 0; i--)
        {
            if (array.GetResolved(i) is PdfDictionary annotation && removed.Contains(annotation))
            {
                array.RemoveAt(i);
            }
        }

        foreach (var item in array)
        {
            if (PdfReference.ResolveIfReference(item) is not PdfDictionary annotation)
                continue;

            if (annotation.GetResolved(AnnotationNames.IRT) is PdfDictionary target && removed.Contains(target))
            {
                annotation.Remove(AnnotationNames.IRT);
            }

            if (annotation.GetResolved(AnnotationNames.Popup) is PdfDictionary popup && removed.Contains(popup))
            {
                annotation.Remove(AnnotationNames.Popup);
            }
        }

        return removed;
    }

    /// <summary>Removes the object references (14.7.5.3) of the structure tree that point to removed annotations.</summary>
    public static void RemoveObjectReferences(PdfDocument document, HashSet<PdfDictionary> removed)
    {
        if (removed.Count == 0 || document.Catalog.GetResolved(PdfNames.StructTreeRoot) is not PdfDictionary root)
            return;

        // Every element, however deep: a reference left would keep the annotation in a saved file
        var walk = new StructureWalk();
        walk.Start(root);
        while (walk.TryPop(out var element))
        {
            switch (element.GetResolved(PdfNames.K))
            {
                case PdfDictionary kid when IsRemovedReference(kid):
                    element.Remove(PdfNames.K);
                    break;
                case PdfDictionary kid:
                    walk.Push(kid);
                    break;
                case PdfArray kids:
                    for (var i = kids.Count - 1; i >= 0; i--)
                    {
                        if (kids.GetResolved(i) is not PdfDictionary kid)
                            continue;

                        if (IsRemovedReference(kid))
                        {
                            kids.RemoveAt(i);
                        }
                        else
                        {
                            walk.Push(kid);
                        }
                    }

                    break;
            }
        }

        bool IsRemovedReference(PdfDictionary kid) => kid.GetName(PdfNames.Type) == ObjrName && kid.GetResolved(ObjName) is PdfDictionary target && removed.Contains(target);
    }
}
