using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Rendering;
using Meziantou.Framework.Pdf.Structure;

namespace Meziantou.Framework.Pdf.Redaction;

/// <summary>
/// What the redactions of the pages of a document share: the fonts and the images they read, and the pages that use the
/// resources of the nodes of the page tree, so that the pages are inspected once and not for each page that is redacted.
/// </summary>
internal sealed class RedactionBatch(PdfDocument document, bool hasSeveralPages) : IDisposable
{
    private const int MaxTreeDepth = 256;

    private Dictionary<PdfDictionary, HashSet<PdfDictionary>>? _inheritingPages;
    private HashSet<PdfDictionary>? _pages;

    // The forms and the images that lost content on the pages, and a copy of each one
    private readonly Dictionary<PdfStream, PdfReference?> _replacements = new(ReferenceEqualityComparer.Instance);

    public RenderCache RenderCache { get; } = new(new PdfRenderOptions { UseSystemFonts = false });

    /// <summary>Gets the annotations removed with the content they are over, and the values of their fields: the structure tree is read once for all the pages.</summary>
    public AnnotationRemovalBatch Annotations { get; } = new(document, redactFields: true);

    public void Dispose()
    {
        RenderCache.Dispose();
        Annotations.Dispose();
        StructureContent.Replace(document, _replacements);
        _replacements.Clear();
    }

    /// <summary>Adds the forms and the images that lost content on a page: once all the pages are redacted, the structure tree does not keep those that no page paints anymore.</summary>
    public void AddReplacements(IReadOnlyDictionary<PdfStream, PdfReference?> replacements)
    {
        foreach (var (source, copy) in replacements)
        {
            if (!_replacements.TryGetValue(source, out var other) || other is null)
            {
                _replacements[source] = copy;
            }
        }
    }

    /// <summary>
    /// Finds the nodes of the page tree whose resources no page inherits once a page has resources of its own: the
    /// resources the page inherited are copied to the page when its content changes.
    /// </summary>
    public List<PdfDictionary> FindUnusedInheritedResources(PdfPage page)
    {
        var result = new List<PdfDictionary>();
        var node = page.Dictionary.GetResolved(PdfNames.Parent) as PdfDictionary;
        for (var depth = 0; node is not null && depth < MaxTreeDepth; depth++)
        {
            // The other pages are inspected only when a node has resources. In a malformed page tree, the parent of the page
            // can be another page: its resources are its own, even when no page inherits them.
            if (node.GetResolved(PdfNames.Resources) is PdfDictionary resources && !IsPage(node) && !IsInheritedByAnotherPage(resources, page))
            {
                result.Add(node);
            }

            node = node.GetResolved(PdfNames.Parent) as PdfDictionary;
        }

        return result;
    }

    private bool IsPage(PdfDictionary node)
    {
        if (!hasSeveralPages)
            return document.Pages.Any(item => ReferenceEquals(item.Dictionary, node));

        _pages ??= new(document.Pages.Select(item => item.Dictionary), ReferenceEqualityComparer.Instance);
        return _pages.Contains(node);
    }

    private bool IsInheritedByAnotherPage(PdfDictionary resources, PdfPage page)
    {
        if (!hasSeveralPages)
            return document.Pages.Any(item => !ReferenceEquals(item.Dictionary, page.Dictionary) && item.Dictionary[PdfNames.Resources] is null && ReferenceEquals(item.Resources, resources));

        if (_inheritingPages is null)
        {
            _inheritingPages = new(ReferenceEqualityComparer.Instance);
            foreach (var item in document.Pages)
            {
                if (item.Dictionary[PdfNames.Resources] is null && item.Resources is { } inherited)
                {
                    if (!_inheritingPages.TryGetValue(inherited, out var list))
                    {
                        list = new(ReferenceEqualityComparer.Instance);
                        _inheritingPages.Add(inherited, list);
                    }

                    list.Add(item.Dictionary);
                }
            }
        }

        if (!_inheritingPages.TryGetValue(resources, out var pages))
            return false;

        // The pages redacted since have resources of their own: each one is removed once
        while (pages.Count > 0)
        {
            PdfDictionary? candidate = null;
            foreach (var item in pages)
            {
                if (!ReferenceEquals(item, page.Dictionary))
                {
                    candidate = item;
                    break;
                }
            }

            if (candidate is null)
                return false;

            if (candidate[PdfNames.Resources] is null)
                return true;

            pages.Remove(candidate);
        }

        return false;
    }
}
