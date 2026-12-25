using Meziantou.Framework.Pdf.Editing;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Structure;

namespace Meziantou.Framework.Pdf;

public sealed partial class PdfDocument
{
    // The entries of an image that say where it is shown, not what it shows
    private static readonly PdfName[] PlacementKeys = [PdfName.Create("OC"), PdfName.Create("StructParent")];

    /// <summary>
    /// Replaces an image XObject by another image: every page, form, pattern and annotation that paints it shows the new
    /// image, at the place of the old one (the unit square of the image, stretched when the proportions differ). The new image
    /// is in the optional content group (<c>/OC</c>) of the old one, and has its place in the logical structure.
    /// </summary>
    /// <param name="image">The reference to the image XObject (<see cref="PdfImageOccurrence.Reference"/>).</param>
    /// <param name="replacement">The new image.</param>
    /// <exception cref="ArgumentNullException"><paramref name="image"/> or <paramref name="replacement"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="image"/> is not an image XObject of this document.</exception>
    public void ReplaceImage(PdfReference image, PdfImage replacement)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(replacement);
        var original = GetImageStream(image);

        // The object takes the dictionary and the data of the new image. Its optional content group and its place in the
        // structure are those of the image that it replaces.
        var stream = replacement.CreateStream(this);
        foreach (var key in PlacementKeys)
        {
            if (original.Dictionary[key] is { } value)
            {
                stream.Dictionary[key] = value;
            }
        }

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
        var formsWithoutImage = new HashSet<PdfStream>(ReferenceEqualityComparer.Instance);
        foreach (var page in Pages)
        {
            if (CanPaint(page, stream, formsWithoutImage))
            {
                editor.EditPage(page);
            }
        }

        RemoveUnpaintedImages(editor.TaggedImages);
        return editor.Count;
    }

    /// <summary>
    /// Removes from the structure tree the images that the pages do not paint anymore: the content of an element is what the
    /// document shows, and a reference would keep the image in the file.
    /// </summary>
    /// <param name="images">The images that were replaced or removed on a page. Those that are still painted are removed from the set.</param>
    internal void RemoveUnpaintedImages(HashSet<PdfStream> images)
    {
        if (images.Count == 0)
            return;

        StructureContent.RemovePainted(this, images);
        foreach (var image in images)
        {
            StructureTree.RemoveObject(image);
        }
    }

    /// <summary>Indicates whether an image is in the resources of a page or of the forms it can paint.</summary>
    /// <param name="page">The page.</param>
    /// <param name="image">The image.</param>
    /// <param name="formsWithoutImage">The forms whose resources, and those of the forms they can paint, do not have the image: looked at once for all the pages.</param>
    private static bool CanPaint(PdfPage page, PdfStream image, HashSet<PdfStream> formsWithoutImage)
    {
        var visited = new HashSet<PdfStream>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<PdfDictionary>();
        try
        {
            if (page.Resources is { } pageResources)
            {
                pending.Push(pageResources);
            }

            while (pending.TryPop(out var resources))
            {
                if (resources.Get<PdfDictionary>(PdfNames.XObject) is not { } xobjects)
                    continue;

                foreach (var name in xobjects.Keys)
                {
                    if (xobjects.GetResolved(name) is not PdfStream stream)
                        continue;

                    if (ReferenceEquals(stream, image))
                        return true;

                    if (stream.Dictionary.GetName(PdfNames.Subtype) == PdfNames.Form && !formsWithoutImage.Contains(stream) && visited.Add(stream) && stream.Dictionary.Get<PdfDictionary>(PdfNames.Resources) is { } formResources)
                    {
                        pending.Push(formResources);
                    }
                }
            }
        }
        catch (PdfException)
        {
            // The edition of the page tells whether what cannot be read matters
            return true;
        }

        formsWithoutImage.UnionWith(visited);
        return false;
    }

    private PdfStream GetImageStream(PdfReference image)
    {
        if (!ReferenceEquals(image.Owner, Objects) || image.Resolve() is not PdfStream stream || stream.Dictionary.GetName(PdfNames.Subtype) != PdfNames.Image)
            throw new ArgumentException("The reference is not an image XObject of this document", nameof(image));

        return stream;
    }
}
