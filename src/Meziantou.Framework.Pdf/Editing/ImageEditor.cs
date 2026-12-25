using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Editing;

/// <summary>Replaces or removes the placements of images: an occurrence of <see cref="PdfPage.GetImages"/>, or every placement of an image XObject.</summary>
internal sealed class ImageEditor : ContentEditor
{
    private const double MatrixTolerance = 1e-6;

    private static readonly PdfName OC = PdfName.Create("OC");

    private readonly PdfImageOccurrence? _occurrence;
    private readonly PdfStream? _stream;
    private readonly PdfImage? _replacement;
    private readonly PdfImageFit _fit;

    // The layers that replace occurrences, by the operator of the page, the image and the rank of the occurrence
    private readonly Dictionary<(int Operation, PdfStream Image, int Ordinal), (PdfImageOccurrence Occurrence, PdfImage[] Layers)>? _layers;

    // The names of the images and of the optional content groups in each content
    private readonly Dictionary<(EditRun Run, object Value), PdfName> _names = [];

    // The forms that paint the images in the place of an image that is the content of a structure element
    private readonly Dictionary<(PdfStream Image, PdfImage First), PdfReference> _taggedForms = [];

    // The placements of each image found in the current operator of the page
    private readonly Dictionary<PdfStream, int> _placementCounts = new(ReferenceEqualityComparer.Instance);

    // The placements of the image of the occurrence found in its operator, to find the occurrence among them
    private int _placementOperation = -1;
    private int _placementCount;

    /// <summary>Replaces (or removes, without <paramref name="replacement"/>) one occurrence.</summary>
    public ImageEditor(PdfImageOccurrence occurrence, PdfImage? replacement, PdfImageFit fit)
        : base(occurrence.Page.Document)
    {
        _occurrence = occurrence;
        _replacement = replacement;
        _fit = fit;
    }

    /// <summary>Replaces occurrences of image XObjects of a page, each by images painted one over the other in its place, stretched.</summary>
    public ImageEditor(PdfDocument document, IEnumerable<(PdfImageOccurrence Occurrence, PdfImage[] Layers)> occurrences)
        : base(document)
    {
        _layers = occurrences.ToDictionary(item => (item.Occurrence.OperationIndex, item.Occurrence.Stream!, item.Occurrence.Ordinal));
        _fit = PdfImageFit.Stretch;
    }

    /// <summary>Removes every placement of an image XObject.</summary>
    public ImageEditor(PdfDocument document, PdfStream stream)
        : base(document)
    {
        _stream = stream;
    }

    public int Count { get; private set; }

    /// <summary>Gets the images replaced or removed that are the content of a structure element: once the pages are edited, <see cref="PdfDocument.RemoveUnpaintedImages"/> removes from the structure those that nothing paints.</summary>
    public HashSet<PdfStream> TaggedImages { get; } = new(ReferenceEqualityComparer.Instance);

    protected override bool OnPaintImage(EditRun run, ImagePaint image)
    {
        PdfImage[] images;
        if (_layers is not null)
        {
            if (FindLayers(image) is not { } layers)
                return false;

            images = layers;
        }
        else
        {
            if (!IsTarget(image))
                return false;

            images = _replacement is null ? [] : [_replacement];
        }

        Count++;
        var taggedImage = image.Stream is { } stream && Document.StructureTree.HasObject(stream) ? stream : null;
        if (taggedImage is not null)
        {
            TaggedImages.Add(taggedImage);
        }

        if (images.Length == 0)
            return true;

        // The group of the image that is replaced: the new images can be used elsewhere, so the group is in the content
        var group = image.IsInline ? null : image.Dictionary[OC];
        if (group is not null)
        {
            run.Emit("BDC", OC, GetName(run, PdfNames.Properties, group, group));
        }

        run.Emit("q");
        if (_fit == PdfImageFit.Fill)
        {
            // The part of the image outside the place is cut
            run.Emit("re", PdfInteger.Get(0), PdfInteger.Get(0), PdfInteger.Get(1), PdfInteger.Get(1));
            run.Emit("W");
            run.Emit("n");
        }

        if (GetFitMatrix(image.Ctm) is { } matrix)
        {
            run.Emit("cm", PdfReal.Get(matrix.A), PdfReal.Get(matrix.B), PdfReal.Get(matrix.C), PdfReal.Get(matrix.D), PdfReal.Get(matrix.E), PdfReal.Get(matrix.F));
        }

        if (taggedImage is not null)
        {
            var form = GetTaggedForm(taggedImage, images);
            run.Emit("Do", GetName(run, PdfNames.XObject, form, form));
        }
        else
        {
            foreach (var item in images)
            {
                run.Emit("Do", GetName(run, PdfNames.XObject, item, item.GetReference(Document)));
            }
        }

        run.Emit("Q");
        if (group is not null)
        {
            run.Emit("EMC");
        }

        return true;
    }

    /// <summary>
    /// Gets the form that paints images in the place of an image that is the content of a structure element, and that is a
    /// content of this element too (14.7.5.3): the new images can be used elsewhere, and there can be several.
    /// </summary>
    private PdfReference GetTaggedForm(PdfStream original, PdfImage[] images)
    {
        if (_taggedForms.TryGetValue((original, images[0]), out var reference))
            return reference;

        var xobjects = new PdfDictionary();
        var content = new StringBuilder();
        for (var i = 0; i < images.Length; i++)
        {
            var name = "Im" + i.ToString(CultureInfo.InvariantCulture);
            xobjects[PdfName.Create(name)] = images[i].GetReference(Document);
            content.Append('/').Append(name).Append(" Do\n");
        }

        var dictionary = new PdfDictionary
        {
            [PdfNames.Type] = PdfNames.XObject,
            [PdfNames.Subtype] = PdfNames.Form,
            [PdfNames.BBox] = PdfArray.FromNumbers(0, 0, 1, 1),
            [PdfNames.Resources] = new PdfDictionary { [PdfNames.XObject] = xobjects },
        };
        reference = Document.Objects.Add(new PdfStream(dictionary, Encoding.ASCII.GetBytes(content.ToString())));
        Document.StructureTree.AddReplacementObject(original, reference, CurrentPage);
        _taggedForms.Add((original, images[0]), reference);
        return reference;
    }

    private PdfName GetName(EditRun run, PdfName category, object key, PdfObject value)
    {
        if (!_names.TryGetValue((run, key), out var name))
        {
            name = run.AddResource(category, value);
            _names.Add((run, key), name);
        }

        return name;
    }

    /// <summary>Gets the images that replace a placement, or <see langword="null"/> when it stays.</summary>
    private PdfImage[]? FindLayers(ImagePaint image)
    {
        if (image.Stream is not { } stream)
            return null;

        if (_placementOperation != PageOperation)
        {
            _placementOperation = PageOperation;
            _placementCounts.Clear();
        }

        ref var count = ref CollectionsMarshal.GetValueRefOrAddDefault(_placementCounts, stream, out _);
        return _layers!.TryGetValue((PageOperation, stream, count++), out var target) && SameMatrix(target.Occurrence.Matrix, image.Ctm) ? target.Layers : null;
    }

    private bool IsTarget(ImagePaint image)
    {
        if (_stream is not null)
            return ReferenceEquals(image.Stream, _stream);

        // The occurrence is the placement of its image in its operator of the page with its rank (the same image painted
        // twice at the same place, with different clips, is two occurrences)
        var occurrence = _occurrence!;
        if (occurrence.IsInline != image.IsInline || !occurrence.IsSameImage(image.Stream, image.InlineData.Span))
            return false;

        if (occurrence.OperationIndex >= 0)
        {
            if (PageOperation != occurrence.OperationIndex)
                return false;

            if (_placementOperation != PageOperation)
            {
                _placementOperation = PageOperation;
                _placementCount = 0;
            }

            if (_placementCount++ != occurrence.Ordinal)
                return false;
        }

        return SameMatrix(occurrence.Matrix, image.Ctm) && (image.IsInline || image.Name?.Value == occurrence.Name);
    }

    private static bool SameMatrix(PdfMatrix left, PdfMatrix right)
    {
        var scale = Math.Max(1, Math.Max(Math.Abs(left.A) + Math.Abs(left.B), Math.Abs(left.C) + Math.Abs(left.D)));
        return Math.Abs(left.A - right.A) <= MatrixTolerance * scale
            && Math.Abs(left.B - right.B) <= MatrixTolerance * scale
            && Math.Abs(left.C - right.C) <= MatrixTolerance * scale
            && Math.Abs(left.D - right.D) <= MatrixTolerance * scale
            && Math.Abs(left.E - right.E) <= MatrixTolerance * scale
            && Math.Abs(left.F - right.F) <= MatrixTolerance * scale;
    }

    /// <summary>Gets the matrix, in the unit square of the place, of the unit square of the replacement; <see langword="null"/> for the identity.</summary>
    private PdfMatrix? GetFitMatrix(PdfMatrix ctm)
    {
        if (_fit == PdfImageFit.Stretch || _replacement is not { Width: > 0, Height: > 0 } image)
            return null;

        var placeWidth = Math.Sqrt((ctm.A * ctm.A) + (ctm.B * ctm.B));
        var placeHeight = Math.Sqrt((ctm.C * ctm.C) + (ctm.D * ctm.D));
        if (!(placeWidth > 0) || !(placeHeight > 0) || !double.IsFinite(placeWidth) || !double.IsFinite(placeHeight))
            return null;

        var placeRatio = placeWidth / placeHeight;
        var imageRatio = (double)image.Width / image.Height;
        var wider = imageRatio > placeRatio;
        if (_fit == PdfImageFit.Fill)
        {
            wider = !wider;
        }

        // The image keeps its proportions: one side takes the whole side of the place, the other is scaled and centered
        if (wider)
        {
            var height = placeRatio / imageRatio;
            return new PdfMatrix(1, 0, 0, height, 0, (1 - height) / 2);
        }

        var width = imageRatio / placeRatio;
        return new PdfMatrix(width, 0, 0, 1, (1 - width) / 2, 0);
    }
}
