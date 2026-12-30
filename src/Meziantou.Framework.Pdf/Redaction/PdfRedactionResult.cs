using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Optimization;

namespace Meziantou.Framework.Pdf;

/// <summary>What <see cref="PdfPage.Redact(IEnumerable{PdfRectangle}, PdfRedactionOptions?)"/> removed from a page.</summary>
public sealed class PdfRedactionResult
{
    private readonly PdfDocument _document;
    private readonly HashSet<PdfStream> _sources = new(ReferenceEqualityComparer.Instance);

    internal PdfRedactionResult(PdfDocument document)
    {
        _document = document;
    }

    /// <summary>Gets the number of glyphs removed from the text of the page and of its forms, the invisible ones included.</summary>
    public int RemovedGlyphCount { get; internal set; }

    /// <summary>Gets the number of subpaths removed: those that lie inside an area, and those of the paths that cross one and cannot be clipped, as their transformation matrix is degenerate or almost degenerate.</summary>
    public int RemovedPathCount { get; internal set; }

    /// <summary>Gets the number of painted paths that cross an area: they are kept, clipped so that nothing of them is painted in the areas.</summary>
    public int ClippedPathCount { get; internal set; }

    /// <summary>
    /// Gets the number of painted shadings (the gradients of the <c>sh</c> operator) that lie inside an area, which are
    /// removed, or cross an area, which are clipped so that they paint nothing in the areas.
    /// </summary>
    public int RedactedShadingCount { get; internal set; }

    /// <summary>Gets the number of images whose pixels in the areas are erased: each one is replaced by a copy without them, or removed when no pixel is left.</summary>
    public int RedactedImageCount { get; internal set; }

    /// <summary>Gets the number of annotations removed.</summary>
    public int RemovedAnnotationCount { get; internal set; }

    /// <summary>Gets a value indicating whether anything was removed from the page.</summary>
    public bool HasChanges => RemovedGlyphCount > 0 || RemovedPathCount > 0 || ClippedPathCount > 0 || RedactedShadingCount > 0 || RedactedImageCount > 0 || RemovedAnnotationCount > 0;

    /// <summary>
    /// Finds the resources that still hold content removed from the page: the forms, the images and the content streams the
    /// redaction replaced on the page, when something else of the document uses them (another placement on the page,
    /// another page, an annotation). A full save writes them with all their content.
    /// </summary>
    /// <returns>The references to the resources, empty when a full save writes none of them.</returns>
    /// <remarks>
    /// The method reads the document as it is when it is called, all its objects: call it once, after the last redaction.
    /// It does not find the copies of the content in other objects, nor the content
    /// <see cref="PdfPage.Redact(IEnumerable{PdfRectangle}, PdfRedactionOptions?)"/> does not change (patterns, soft masks
    /// of the graphics state, Type 3 glyphs).
    /// </remarks>
    /// <exception cref="PdfException">The document cannot be read.</exception>
    public IReadOnlyList<PdfReference> FindRetainedResources()
    {
        if (_sources.Count == 0)
            return [];

        var result = new List<PdfReference>();
        foreach (var (stream, reference) in ObjectGraph.Build(_document).Streams)
        {
            if (reference is not null && _sources.Contains(stream))
            {
                result.Add(reference);
            }
        }

        return result;
    }

    /// <summary>Indicates whether a value is a stream whose content is removed from the page, or a reference to one.</summary>
    internal bool IsSource(PdfObject value)
    {
        if (_sources.Count == 0)
            return false;

        try
        {
            return PdfReference.ResolveIfReference(value) is PdfStream stream && _sources.Contains(stream);
        }
        catch (PdfException)
        {
            return false;
        }
    }

    /// <summary>Adds a stream whose content is removed from the page: the page uses a copy instead.</summary>
    internal void AddSource(PdfStream? stream)
    {
        if (stream is not null)
        {
            _sources.Add(stream);
        }
    }
}
