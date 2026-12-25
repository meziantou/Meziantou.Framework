using Meziantou.Framework.Pdf.Editing;

namespace Meziantou.Framework.Pdf;

public sealed partial class PdfPage
{
    /// <summary>
    /// Replaces an image the page paints by another image, at the same place: the content shows the new image where it showed
    /// the occurrence, in the content of the page or in a copy of the form that paints it.
    /// </summary>
    /// <param name="occurrence">The image, as <see cref="GetImages"/> found it on this page since its last change.</param>
    /// <param name="image">The new image.</param>
    /// <param name="fit">How the new image fills the place of the old one.</param>
    /// <returns>Whether the occurrence was found and replaced.</returns>
    /// <remarks>
    /// An image XObject that other placements, pages or forms paint stays for them: only this placement changes. To change
    /// every placement of an image XObject, replace the object itself (<see cref="PdfDocument.ReplaceImage"/>). When the old
    /// image is in an optional content group (<c>/OC</c>), the new one is shown and hidden with the group. When it is the content of
    /// an element of the structure tree, the new one is too.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="occurrence"/> or <paramref name="image"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The occurrence is on another page.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="fit"/> is not a value of the enumeration.</exception>
    /// <exception cref="PdfException">The content of the page cannot be read.</exception>
    public bool ReplaceImage(PdfImageOccurrence occurrence, PdfImage image, PdfImageFit fit = PdfImageFit.Fit)
    {
        ArgumentNullException.ThrowIfNull(occurrence);
        ArgumentNullException.ThrowIfNull(image);
        if (!Enum.IsDefined(fit))
            throw new ArgumentOutOfRangeException(nameof(fit));

        return EditImage(occurrence, image, fit);
    }

    /// <summary>Removes an image the page paints: the content no longer shows the occurrence, in the content of the page or in a copy of the form that paints it.</summary>
    /// <param name="occurrence">The image, as <see cref="GetImages"/> found it on this page since its last change.</param>
    /// <returns>Whether the occurrence was found and removed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="occurrence"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The occurrence is on another page.</exception>
    /// <exception cref="PdfException">The content of the page cannot be read.</exception>
    public bool RemoveImage(PdfImageOccurrence occurrence)
    {
        ArgumentNullException.ThrowIfNull(occurrence);
        return EditImage(occurrence, image: null, PdfImageFit.Stretch);
    }

    private bool EditImage(PdfImageOccurrence occurrence, PdfImage? image, PdfImageFit fit)
    {
        if (!ReferenceEquals(occurrence.Page.Dictionary, Dictionary))
            throw new ArgumentException("The image must be found on this page", nameof(occurrence));

        var editor = new ImageEditor(occurrence, image, fit);
        editor.EditPage(this);
        Document.RemoveUnpaintedImages(editor.TaggedImages);
        return editor.Count > 0;
    }
}
