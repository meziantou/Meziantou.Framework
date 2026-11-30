using Meziantou.Framework.Pdf.Content;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf;

/// <summary>Finds the images the content of a page paints, and the transformation matrix each is painted with.</summary>
internal static class PdfImageExtractor
{
    private const int MaxFormDepth = 32;
    private const int MaxOccurrences = 100_000;

    // The work of a page, as for the text extraction and the redaction: four bytes of content, or an operator
    private const long MaxOperations = 200_000_000;

    public static List<PdfImageOccurrence> Extract(PdfPage page)
    {
        var result = new List<PdfImageOccurrence>();
        var forms = new HashSet<PdfStream>(ReferenceEqualityComparer.Instance);
        var operation = -1;
        var work = 0L;
        Run(page, page.GetContentData(), page.Resources, PdfMatrix.Identity, forms, depth: 0, result, ref operation, ref work);
        return result;
    }

    private static void Run(PdfPage page, ReadOnlyMemory<byte> content, PdfDictionary? resources, PdfMatrix initial, HashSet<PdfStream> forms, int depth, List<PdfImageOccurrence> result, ref int operation, ref long work)
    {
        Charge(ref work, (content.Length / 4) + 1);
        var reader = new ContentStreamReader(content);
        var operands = new List<PdfObject>();
        var states = new Stack<PdfMatrix>();
        var ctm = initial;
        while (reader.TryRead(operands, out var name))
        {
            Charge(ref work, 1);

            // The index of the operator of the page: the images of a form get the index of its Do
            if (depth == 0)
            {
                operation++;
            }

            switch (name)
            {
                case "q":
                    states.Push(ctm);
                    break;
                case "Q" when states.Count > 0:
                    ctm = states.Pop();
                    break;
                case "cm" when operands.Count >= 6:
                    // The last operands, as the renderer and the text extraction read them when there are too many
                    double Get(int index) => operands[operands.Count - 6 + index] is PdfNumber number ? number.DoubleValue : 0;
                    ctm = new PdfMatrix(Get(0), Get(1), Get(2), Get(3), Get(4), Get(5)) * ctm;
                    break;
                case "BI" when operands.Count == 2 && operands[0] is PdfDictionary inline && operands[1] is PdfString data:
                    Add(result, PdfImageOccurrence.FromInline(page, ctm, inline, data.Bytes, resources).WithOperation(operation));
                    break;
                case "Do" when operands.Count >= 1 && operands[^1] is PdfName xobjectName:
                    var value = resources?.Get<PdfDictionary>(PdfNames.XObject)?[xobjectName];
                    if (value is null || PdfReference.ResolveIfReference(value) is not PdfStream stream)
                        break;

                    var subtype = stream.Dictionary.GetName(PdfNames.Subtype);
                    if (subtype == PdfNames.Image)
                    {
                        Add(result, PdfImageOccurrence.FromXObject(page, ctm, stream, xobjectName.Value, value as PdfReference, resources).WithOperation(operation));
                    }
                    else if (subtype == PdfNames.Form && forms.Add(stream))
                    {
                        if (depth >= MaxFormDepth)
                            throw new PdfResourceLimitException($"The forms of the page are nested more than {MaxFormDepth} levels deep: its images are not all found");

                        // A form paints its content with its matrix, and its resources or those of the page (8.10.1)
                        var matrix = stream.Dictionary.Get<PdfArray>(PdfNames.Matrix) is { Count: 6 } values
                            ? new PdfMatrix(values.GetNumber(0), values.GetNumber(1), values.GetNumber(2), values.GetNumber(3), values.GetNumber(4), values.GetNumber(5))
                            : PdfMatrix.Identity;
                        Run(page, stream.GetDecodedData(), stream.Dictionary.Get<PdfDictionary>(PdfNames.Resources) ?? resources, matrix * ctm, forms, depth + 1, result, ref operation, ref work);
                        forms.Remove(stream);
                    }

                    break;
            }
        }
    }

    private static void Add(List<PdfImageOccurrence> result, PdfImageOccurrence occurrence)
    {
        if (result.Count >= MaxOccurrences)
            throw new PdfResourceLimitException($"The page paints more than {MaxOccurrences} images");

        result.Add(occurrence);
    }

    private static void Charge(ref long work, long count)
    {
        work += count;
        if (work > MaxOperations)
            throw new PdfResourceLimitException($"Finding the images of the page runs more than {MaxOperations} operators");
    }
}
