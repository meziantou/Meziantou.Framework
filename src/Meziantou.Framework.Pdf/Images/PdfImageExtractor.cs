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

    public static List<PdfImageOccurrence> Extract(PdfPage page) => Extract(page, page.GetContentData());

    /// <summary>Finds the images that the decoded content of a page paints.</summary>
    public static List<PdfImageOccurrence> Extract(PdfPage page, byte[] content)
    {
        var result = new List<PdfImageOccurrence>();
        var forms = new HashSet<PdfStream>(ReferenceEqualityComparer.Instance);
        var operation = -1;
        var work = 0L;
        Run(page, content, page.Resources, PdfMatrix.Identity, forms, depth: 0, result, ref operation, ref work);
        return result;
    }

    private static void Run(PdfPage page, ReadOnlyMemory<byte> content, PdfDictionary? resources, PdfMatrix initial, HashSet<PdfStream> forms, int depth, List<PdfImageOccurrence> result, ref int operation, ref long work)
    {
        Charge(ref work, (content.Length / 4) + 1);
        var reader = new ContentStreamReader(content);
        var states = new Stack<PdfMatrix>();
        var ctm = initial;
        while (reader.TryRead(out var name))
        {
            var operands = reader.Operands;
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
                case "cm" when operands.Length >= 6:
                    // The last operands, as the renderer and the text extraction read them when there are too many
                    var values = operands[^6..];
                    ctm = new PdfMatrix(Number(values[0]), Number(values[1]), Number(values[2]), Number(values[3]), Number(values[4]), Number(values[5])) * ctm;
                    break;
                case "BI" when operands.Length == 2 && operands[0].Object is PdfDictionary inline && operands[1].Object is PdfString data:
                    Add(result, PdfImageOccurrence.FromInline(page, ctm, inline, data.Bytes, resources).WithOperation(operation));
                    break;
                case "Do" when operands.Length >= 1 && reader.TryGetName(operands[^1], out var xobjectName):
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
                        var matrix = stream.Dictionary.Get<PdfArray>(PdfNames.Matrix) is { Count: 6 } array
                            ? new PdfMatrix(array.GetNumber(0), array.GetNumber(1), array.GetNumber(2), array.GetNumber(3), array.GetNumber(4), array.GetNumber(5))
                            : PdfMatrix.Identity;
                        Run(page, stream.GetDecodedData(), stream.Dictionary.Get<PdfDictionary>(PdfNames.Resources) ?? resources, matrix * ctm, forms, depth + 1, result, ref operation, ref work);
                        forms.Remove(stream);
                    }

                    break;
            }
        }
    }

    private static double Number(in ContentOperand operand) => operand.TryGetNumber(out var value) ? value : 0;

    private static void Add(List<PdfImageOccurrence> result, PdfImageOccurrence occurrence)
    {
        if (result.Count >= MaxOccurrences)
            throw new PdfResourceLimitException($"The page paints more than {MaxOccurrences} images");

        // The placements of an operator are consecutive
        for (var i = result.Count - 1; i >= 0 && result[i].OperationIndex == occurrence.OperationIndex; i--)
        {
            if (result[i].IsSameImage(occurrence.Stream, occurrence.Stream is null ? occurrence.EncodedData.Span : default))
            {
                occurrence.Ordinal++;
            }
        }

        result.Add(occurrence);
    }

    private static void Charge(ref long work, long count)
    {
        work += count;
        if (work > MaxOperations)
            throw new PdfResourceLimitException($"Finding the images of the page runs more than {MaxOperations} operators");
    }
}
