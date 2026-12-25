using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Structure;

/// <summary>
/// The forms and the images that an operation replaces on the pages by other ones. Once all the pages are changed, the
/// structure tree does not refer to those that no page paints anymore: a reference would keep them, with what they show, in
/// the saved file. The structure and the pages are read once for all the pages of the operation.
/// </summary>
internal sealed class StructureContentBatch(PdfDocument document)
{
    // One of the copies that replace each stream: null when nothing replaces it
    private readonly Dictionary<PdfStream, PdfReference?> _replacements = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<PdfStream> _images = new(ReferenceEqualityComparer.Instance);

    /// <summary>Adds a form or an image that a page paints another stream instead of.</summary>
    /// <param name="source">The form or the image.</param>
    /// <param name="copy">The stream that replaces it, whose marked content and structure keys are the same, or <see langword="null"/> when nothing replaces it.</param>
    public void AddReplacement(PdfStream source, PdfReference? copy)
    {
        if (!_replacements.TryGetValue(source, out var other) || other is null)
        {
            _replacements[source] = copy;
        }
    }

    /// <summary>Adds an image that is the content of a structure element, and that a page does not paint anymore: what replaces it is already in the structure.</summary>
    public void AddImage(PdfStream image) => _images.Add(image);

    /// <summary>Updates the structure tree, once the pages are changed.</summary>
    public void Complete()
    {
        StructureContent.Replace(document, _replacements);
        _replacements.Clear();
        if (_images.Count > 0)
        {
            StructureContent.RemovePainted(document, _images);
            foreach (var image in _images)
            {
                document.StructureTree.RemoveObject(image);
            }

            _images.Clear();
        }
    }
}
