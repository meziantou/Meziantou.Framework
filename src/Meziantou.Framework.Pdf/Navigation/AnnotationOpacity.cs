using System.Runtime.CompilerServices;
using System.Text;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf;

/// <summary>
/// Writes the constant opacity of an annotation (<c>/CA</c>, <c>/ca</c>) in the appearances the library draws for it. The
/// viewers do not apply these entries to an annotation that has an appearance (ISO 32000-2, 12.5.2, table 166): the
/// appearance has the opacity itself.
/// </summary>
internal static class AnnotationOpacity
{
    private static readonly PdfName StateName = PdfName.Create("GS0");
    private static readonly PdfName FormName = PdfName.Create("Fm0");
    private static readonly PdfName TransparencyName = PdfName.Create("Transparency");
    private static readonly PdfName MultiplyName = PdfName.Create("Multiply");

    // The appearances that the library gave to the annotations, by the dictionary of the annotation: a new opacity changes
    // them, and leaves the appearances that were read from a file, whose opacity is unknown
    private static readonly ConditionalWeakTable<PdfDictionary, Appearance> Appearances = [];

    /// <summary>Sets the normal appearance of an annotation to a stream drawn by the library, with the opacity of the annotation.</summary>
    /// <param name="document">The document of the annotation.</param>
    /// <param name="annotation">The annotation dictionary.</param>
    /// <param name="content">The stream, drawn without the opacity.</param>
    public static void SetAppearance(PdfDocument document, PdfDictionary annotation, PdfReference content)
    {
        var appearance = new Appearance { Content = content, Current = content };
        annotation[AnnotationNames.AP] = new PdfDictionary { [PdfNames.N] = content };
        Appearances.AddOrUpdate(annotation, appearance);
        UpdateAppearance(document, annotation);
    }

    /// <summary>Changes the opacity of the appearance of an annotation to the one of its dictionary, when the library drew the appearance (<see cref="SetAppearance"/>).</summary>
    public static void UpdateAppearance(PdfDocument document, PdfDictionary annotation)
    {
        if (!Appearances.TryGetValue(annotation, out var appearance)
            || annotation.Get<PdfDictionary>(AnnotationNames.AP) is not { } appearances
            || !ReferenceEquals(appearances.GetResolved(PdfNames.N), PdfReference.ResolveIfReference(appearance.Current)))
        {
            return;
        }

        var content = (PdfStream)PdfReference.ResolveIfReference(appearance.Content);
        var dictionary = CreateDictionary(annotation, content, appearance.Content);
        if (dictionary is null)
        {
            appearance.Current = appearance.Content;
        }
        else
        {
            // The next opacities use the same object: a document does not get one for each value that a user tries
            appearance.Translucent ??= document.Objects.Add(CreateStream(dictionary));
            var stream = (PdfStream)PdfReference.ResolveIfReference(appearance.Translucent);
            stream.Dictionary[PdfNames.Resources] = dictionary[PdfNames.Resources];
            appearance.Current = appearance.Translucent;
        }

        appearances[PdfNames.N] = appearance.Current;
    }

    /// <summary>Gets an appearance drawn by the library with the opacity of the annotation: the stream itself when the annotation is opaque.</summary>
    /// <param name="document">The document that gets the stream as an object, or <see langword="null"/> when the appearance is not written.</param>
    /// <param name="annotation">The annotation dictionary.</param>
    /// <param name="content">The stream, drawn without the opacity.</param>
    public static PdfStream Apply(PdfDocument? document, PdfDictionary annotation, PdfStream content)
        => HasOpacity(annotation) && CreateDictionary(annotation, content, (PdfObject?)document?.Objects.Add(content) ?? content) is { } dictionary ? CreateStream(dictionary) : content;

    private static bool HasOpacity(PdfDictionary annotation) => ReadAlphas(annotation) is not (1, 1);

    /// <summary>
    /// Creates the dictionary of a form that paints an appearance with the opacity of an annotation; <see langword="null"/>
    /// when the annotation is opaque. The appearance is painted as a transparency group (11.6.6), so that its overlapping
    /// parts do not darken. The opacity of the non-stroking operations of PDF 2.0 (<c>/ca</c>), when it differs, is the
    /// alpha of what they paint: there is no group then.
    /// </summary>
    private static PdfDictionary? CreateDictionary(PdfDictionary annotation, PdfStream content, PdfObject contentObject)
    {
        var (strokeAlpha, fillAlpha) = ReadAlphas(annotation);
        if (strokeAlpha == fillAlpha && strokeAlpha < 1)
        {
            content.Dictionary[PdfNames.Group] = new PdfDictionary
            {
                [PdfNames.Type] = PdfNames.Group,
                [PdfNames.S] = TransparencyName,
                [PdfNames.I] = PdfBoolean.True,
            };
        }
        else
        {
            content.Dictionary.Remove(PdfNames.Group);
        }

        if (strokeAlpha == 1 && fillAlpha == 1)
            return null;

        var state = new PdfDictionary
        {
            [AnnotationNames.CA] = PdfObjectFactory.Number(strokeAlpha),
            [AnnotationNames.CALower] = PdfObjectFactory.Number(fillAlpha),
        };

        // The blend mode of a highlight has nothing to mix with inside the group: the group has it too
        if (annotation.GetName(PdfNames.Subtype)?.Value == "Highlight")
        {
            state[PdfName.Create("BM")] = MultiplyName;
        }

        // The appearance applies its own matrix: the bounding box of this form contains the transformed one
        _ = PdfRectangle.TryRead(content.Dictionary.Get<PdfArray>(PdfNames.BBox), out var box);
        var matrix = content.Dictionary.Get<PdfArray>(PdfNames.Matrix) is { Count: 6 } values
            ? new PdfMatrix(values.GetNumber(0), values.GetNumber(1), values.GetNumber(2), values.GetNumber(3), values.GetNumber(4), values.GetNumber(5))
            : PdfMatrix.Identity;
        var (x0, y0) = matrix.Transform(box.Left, box.Bottom);
        var (x1, y1) = matrix.Transform(box.Right, box.Top);
        var (x2, y2) = matrix.Transform(box.Left, box.Top);
        var (x3, y3) = matrix.Transform(box.Right, box.Bottom);
        return new PdfDictionary
        {
            [PdfNames.Type] = PdfNames.XObject,
            [PdfNames.Subtype] = PdfNames.Form,
            [PdfNames.BBox] = PdfArray.FromNumbers(
                Math.Min(Math.Min(x0, x1), Math.Min(x2, x3)),
                Math.Min(Math.Min(y0, y1), Math.Min(y2, y3)),
                Math.Max(Math.Max(x0, x1), Math.Max(x2, x3)),
                Math.Max(Math.Max(y0, y1), Math.Max(y2, y3))),
            [PdfNames.Resources] = new PdfDictionary
            {
                [PdfNames.ExtGState] = new PdfDictionary { [StateName] = state },
                [PdfNames.XObject] = new PdfDictionary { [FormName] = contentObject },
            },
        };
    }

    private static PdfStream CreateStream(PdfDictionary dictionary) => new(dictionary, Encoding.Latin1.GetBytes("/GS0 gs /Fm0 Do"));

    private static (double Stroke, double Fill) ReadAlphas(PdfDictionary annotation)
    {
        var stroke = ReadAlpha(annotation, AnnotationNames.CA) ?? 1;
        return (stroke, ReadAlpha(annotation, AnnotationNames.CALower) ?? stroke);
    }

    private static double? ReadAlpha(PdfDictionary annotation, PdfName key) => annotation.GetResolved(key) is PdfNumber number && double.IsFinite(number.DoubleValue) ? Math.Clamp(number.DoubleValue, 0, 1) : null;

    private sealed class Appearance
    {
        /// <summary>Gets the stream drawn without the opacity.</summary>
        public required PdfReference Content { get; init; }

        /// <summary>Gets or sets the stream that paints <see cref="Content"/> with the opacity.</summary>
        public PdfReference? Translucent { get; set; }

        /// <summary>Gets or sets the stream the annotation has.</summary>
        public required PdfReference Current { get; set; }
    }
}
