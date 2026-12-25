using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf;

/// <summary>
/// The annotations an operation removes from the pages of a document, with the references to them. The annotations of a
/// page that are removed one by one are removed together, and the structure tree is read once, at the end: reading them for
/// each annotation takes a time that grows with the square of the size of the document.
/// </summary>
/// <param name="document">The document.</param>
/// <param name="redactFields">Whether the values of the fields removed with their widgets must not stay in the document: see <see cref="PdfInteractiveForm.RedactFields"/>.</param>
/// <remarks>The object references of the structure tree stay until <see cref="Complete"/> or <see cref="Dispose"/>.</remarks>
internal sealed class AnnotationRemovalBatch(PdfDocument document, bool redactFields = false) : IDisposable
{
    // The annotations already removed from their page, whose references in the structure tree are left
    private readonly HashSet<PdfDictionary> _removed = new(ReferenceEqualityComparer.Instance);

    // The page whose annotations are being removed one by one: those it has left, its pop-ups by parent, and those to remove
    private readonly HashSet<PdfDictionary> _pageAnnotations = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<PdfDictionary, List<PdfDictionary>> _popups = new(ReferenceEqualityComparer.Instance);
    private readonly List<(PdfObject Item, PdfDictionary Dictionary)> _pending = [];
    private PdfPage? _page;

    /// <summary>Removes an annotation of a page. The annotation can stay on the page until <see cref="CompletePage"/>.</summary>
    /// <returns><see langword="true"/> when the annotation was on the page, and neither it nor the annotation it is the pop-up of was removed.</returns>
    public bool Remove(PdfPage page, PdfAnnotation annotation)
    {
        if (page != _page)
        {
            CompletePage();
            LoadPage(page);
        }

        if (!_pageAnnotations.Remove(annotation.Dictionary))
            return false;

        _pending.Add(((PdfObject?)annotation.Reference ?? annotation.Dictionary, annotation.Dictionary));
        if (_popups.TryGetValue(annotation.Dictionary, out var popups))
        {
            _pageAnnotations.ExceptWith(popups);
        }

        return true;
    }

    /// <summary>Removes annotations of a page, which no longer has them when the method returns.</summary>
    public void Remove(PdfPage page, IEnumerable<(PdfObject Item, PdfDictionary Dictionary)> annotations)
    {
        CompletePage();
        _removed.UnionWith(AnnotationRemover.RemoveFromPage(page, annotations, removeFields: true, redactFields));
    }

    /// <summary>Removes the annotations from the last page.</summary>
    public void CompletePage()
    {
        if (_page is not { } page)
            return;

        _page = null;
        if (_pending.Count > 0)
        {
            _removed.UnionWith(AnnotationRemover.RemoveFromPage(page, _pending, removeFields: true, redactFields));
        }

        _pending.Clear();
        _pageAnnotations.Clear();
        _popups.Clear();
    }

    /// <summary>Removes the annotations from the last page, and the references of the structure tree to all the annotations.</summary>
    public void Complete()
    {
        CompletePage();
        AnnotationRemover.RemoveObjectReferences(document, _removed);
        _removed.Clear();
    }

    public void Dispose() => Complete();

    private void LoadPage(PdfPage page)
    {
        _page = page;
        if (page.Dictionary.Get<PdfArray>(PdfNames.Annots) is not { } array)
            return;

        for (var i = 0; i < array.Count; i++)
        {
            if (array.GetResolved(i) is not PdfDictionary annotation)
                continue;

            _pageAnnotations.Add(annotation);
            if (AnnotationRemover.GetPopupParent(annotation) is { } parent)
            {
                if (!_popups.TryGetValue(parent, out var popups))
                {
                    popups = [];
                    _popups.Add(parent, popups);
                }

                popups.Add(annotation);
            }
        }
    }
}
