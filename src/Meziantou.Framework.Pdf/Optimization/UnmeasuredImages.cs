using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Optimization;

/// <summary>
/// The images painted at a size that <see cref="PdfPage.GetImages"/> does not give: the images of the annotations, the
/// patterns, the soft masks and the Type 3 fonts, and all the images of the pages whose content cannot be read.
/// </summary>
internal sealed class UnmeasuredImages
{
    private static readonly PdfName[] UnmeasuredCategories = [PdfNames.Pattern, PdfNames.Font, PdfNames.ExtGState];

    private readonly HashSet<PdfDictionary> _images = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<PdfObject> _measured = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<PdfObject> _unmeasured = new(ReferenceEqualityComparer.Instance);

    // An object that cannot be read can refer to any image
    private bool _isUnknown;

    /// <summary>Gets a value indicating whether the sizes an image is painted at are not all known.</summary>
    public bool Contains(PdfDictionary image) => _isUnknown || _images.Contains(image);

    /// <summary>Adds the images of a page.</summary>
    /// <param name="page">The page.</param>
    /// <param name="isMeasured">Whether the sizes of the images its content paints are known.</param>
    public void AddPage(PdfPage page, bool isMeasured)
    {
        var pending = new Stack<(PdfObject Value, bool IsMeasured)>();
        try
        {
            if (page.Resources is { } resources)
            {
                pending.Push((resources, isMeasured));
            }

            if (page.Dictionary[PdfNames.Annots] is { } annotations)
            {
                pending.Push((annotations, false));
            }

            while (pending.TryPop(out var item))
            {
                Visit(PdfReference.ResolveIfReference(item.Value), item.IsMeasured, pending);
            }
        }
        catch (PdfException)
        {
            _isUnknown = true;
        }
    }

    private void Visit(PdfObject value, bool isMeasured, Stack<(PdfObject Value, bool IsMeasured)> pending)
    {
        if (value is not (PdfDictionary or PdfArray or PdfStream))
            return;

        // What was visited as unmeasured has nothing left to find
        if (_unmeasured.Contains(value) || !(isMeasured ? _measured : _unmeasured).Add(value))
            return;

        switch (value)
        {
            case PdfArray array:
                foreach (var child in array)
                {
                    pending.Push((child, isMeasured));
                }

                break;

            case PdfStream { Dictionary: var image } when image.GetName(PdfNames.Subtype) == PdfNames.Image:
                if (!isMeasured)
                {
                    _images.Add(image);
                    if (image.GetResolved(PdfNames.SMask) is PdfStream softMask)
                    {
                        _images.Add(softMask.Dictionary);
                    }
                }

                break;

            case PdfStream stream:
                PushEntries(stream.Dictionary);
                break;

            // The other pages, which the annotations (/P) and the destinations lead to, are not entered
            case PdfDictionary dictionary when !(dictionary.IsType(PdfNames.Page) || dictionary.IsType(PdfNames.Pages)):
                PushEntries(dictionary);
                break;
        }

        void PushEntries(PdfDictionary dictionary)
        {
            foreach (var (key, child) in dictionary)
            {
                pending.Push((child, isMeasured && !UnmeasuredCategories.Contains(key)));
            }
        }
    }
}
