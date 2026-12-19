using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Editing;

/// <summary>Replaces or removes the placements of images: an occurrence of <see cref="PdfPage.GetImages"/>, or every placement of an image XObject.</summary>
internal sealed class ImageEditor : ContentEditor
{
    private const double MatrixTolerance = 1e-6;

    private readonly PdfImageOccurrence? _occurrence;
    private readonly PdfStream? _stream;
    private readonly PdfImage? _replacement;
    private readonly IReadOnlyList<PdfImage>? _layers;
    private readonly PdfImageFit _fit;
    private readonly Dictionary<EditRun, PdfName[]> _names = new(ReferenceEqualityComparer.Instance);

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

    /// <summary>Replaces one occurrence by images painted one over the other in its place, stretched.</summary>
    public ImageEditor(PdfImageOccurrence occurrence, IReadOnlyList<PdfImage> layers)
        : base(occurrence.Page.Document)
    {
        _occurrence = occurrence;
        _replacement = layers[0];
        _layers = layers;
        _fit = PdfImageFit.Stretch;
    }

    /// <summary>Removes every placement of an image XObject.</summary>
    public ImageEditor(PdfDocument document, PdfStream stream)
        : base(document)
    {
        _stream = stream;
    }

    public int Count { get; private set; }

    protected override bool OnPaintImage(EditRun run, ImagePaint image)
    {
        if (!IsTarget(image))
            return false;

        Count++;
        if (_replacement is null)
            return true;

        if (!_names.TryGetValue(run, out var names))
        {
            var images = _layers ?? [_replacement];
            names = new PdfName[images.Count];
            for (var i = 0; i < images.Count; i++)
            {
                names[i] = run.AddResource(PdfNames.XObject, images[i].GetReference(Document));
            }

            _names.Add(run, names);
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

        foreach (var name in names)
        {
            run.Emit("Do", name);
        }

        run.Emit("Q");
        return true;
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
