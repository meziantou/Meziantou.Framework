using Meziantou.Framework.Pdf.Editing;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf;

public sealed partial class PdfDocument
{
    /// <summary>
    /// Replaces an image XObject by another image: every page, form, pattern and annotation that paints it shows the new
    /// image, at the place of the old one (the unit square of the image, stretched when the proportions differ).
    /// </summary>
    /// <param name="image">The reference to the image XObject (<see cref="PdfImageOccurrence.Reference"/>).</param>
    /// <param name="replacement">The new image.</param>
    /// <exception cref="ArgumentNullException"><paramref name="image"/> or <paramref name="replacement"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="image"/> is not an image XObject of this document.</exception>
    public void ReplaceImage(PdfReference image, PdfImage replacement)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(replacement);
        GetImageStream(image);

        // The new image is written as a new object, then the old object takes its dictionary and data
        var stream = (PdfStream)replacement.GetReference(this).Resolve()!;
        Objects.Set(image, stream);
    }

    /// <summary>
    /// Removes the placements of an image XObject from the pages: the content of each page, and of the forms it paints
    /// (copied first, so that the forms the pages do not paint keep it), no longer shows the image.
    /// </summary>
    /// <param name="image">The reference to the image XObject (<see cref="PdfImageOccurrence.Reference"/>).</param>
    /// <returns>The number of placements removed.</returns>
    /// <remarks>The patterns, the soft masks and the appearances of the annotations that paint the image keep it.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="image"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="image"/> is not an image XObject of this document.</exception>
    /// <exception cref="PdfException">The content of a page cannot be read.</exception>
    public int RemoveImage(PdfReference image)
    {
        ArgumentNullException.ThrowIfNull(image);
        var stream = GetImageStream(image);
        var editor = new ImageEditor(this, stream);
        foreach (var page in Pages)
        {
            editor.EditPage(page);
        }

        return editor.Count;
    }

    private PdfStream GetImageStream(PdfReference image)
    {
        if (!ReferenceEquals(image.Owner, Objects) || image.Resolve() is not PdfStream stream || stream.Dictionary.GetName(PdfNames.Subtype) != PdfNames.Image)
            throw new ArgumentException("The reference is not an image XObject of this document", nameof(image));

        return stream;
    }
}
