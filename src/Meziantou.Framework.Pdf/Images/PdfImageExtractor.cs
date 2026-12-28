using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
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

    // Forms can paint other forms several times each, so a few of them are painted billions of times. Painting one costs more
    // than an operator, even when it is empty
    private const int FormCost = 100;

    public static List<PdfImageOccurrence> Extract(PdfPage page) => Extract(page, page.GetContentData());

    /// <summary>Finds the images that the decoded content of a page paints.</summary>
    public static List<PdfImageOccurrence> Extract(PdfPage page, byte[] content)
    {
        var result = new ImageList();
        var forms = new HashSet<PdfStream>(ReferenceEqualityComparer.Instance);
        var formData = new Dictionary<PdfStream, byte[]>(ReferenceEqualityComparer.Instance);
        var operation = -1;
        var work = 0L;
        Run(page, content, page.Resources, PdfMatrix.Identity, forms, formData, depth: 0, result, ref operation, ref work);
        return result.Occurrences;
    }

    private static void Run(PdfPage page, ReadOnlyMemory<byte> content, PdfDictionary? resources, PdfMatrix initial, HashSet<PdfStream> forms, Dictionary<PdfStream, byte[]> formData, int depth, ImageList result, ref int operation, ref long work)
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
                case "BI" when operands.Length == 2 && operands[0].Object is PdfDictionary inline && operands[1].Object is PdfString inlineData:
                    result.Add(PdfImageOccurrence.FromInline(page, ctm, inline, inlineData.Bytes, resources).WithOperation(operation));
                    break;
                case "Do" when operands.Length >= 1 && reader.TryGetName(operands[^1], out var xobjectName):
                    var value = resources?.Get<PdfDictionary>(PdfNames.XObject)?[xobjectName];
                    if (value is null || PdfReference.ResolveIfReference(value) is not PdfStream stream)
                        break;

                    var subtype = stream.Dictionary.GetName(PdfNames.Subtype);
                    if (subtype == PdfNames.Image)
                    {
                        result.Add(PdfImageOccurrence.FromXObject(page, ctm, stream, xobjectName.Value, value as PdfReference, resources).WithOperation(operation));
                    }
                    else if (subtype == PdfNames.Form && forms.Add(stream))
                    {
                        if (depth >= MaxFormDepth)
                            throw new PdfResourceLimitException($"The forms of the page are nested more than {MaxFormDepth} levels deep: its images are not all found");

                        // A form paints its content with its matrix, and its resources or those of the page (8.10.1)
                        var matrix = stream.Dictionary.Get<PdfArray>(PdfNames.Matrix) is { Count: 6 } array
                            ? new PdfMatrix(array.GetNumber(0), array.GetNumber(1), array.GetNumber(2), array.GetNumber(3), array.GetNumber(4), array.GetNumber(5))
                            : PdfMatrix.Identity;
                        Charge(ref work, FormCost);
                        if (!formData.TryGetValue(stream, out var data))
                        {
                            data = stream.GetDecodedData();
                            formData.Add(stream, data);
                        }

                        Run(page, data, stream.Dictionary.Get<PdfDictionary>(PdfNames.Resources) ?? resources, matrix * ctm, forms, formData, depth + 1, result, ref operation, ref work);
                        forms.Remove(stream);
                    }

                    break;
            }
        }
    }

    private static double Number(in ContentOperand operand) => operand.TryGetNumber(out var value) ? value : 0;

    private static void Charge(ref long work, long count)
    {
        work += count;
        if (work > MaxOperations)
            throw new PdfResourceLimitException($"Finding the images of the page runs more than {MaxOperations} operators");
    }

    /// <summary>The images found, and how many times each operator of the page paints each of them.</summary>
    private sealed class ImageList
    {
        private readonly Dictionary<ImageKey, int> _counts = [];

        public List<PdfImageOccurrence> Occurrences { get; } = [];

        public void Add(PdfImageOccurrence occurrence)
        {
            if (Occurrences.Count >= MaxOccurrences)
                throw new PdfResourceLimitException($"The page paints more than {MaxOccurrences} images");

            ref var count = ref CollectionsMarshal.GetValueRefOrAddDefault(_counts, new ImageKey(occurrence), out _);
            occurrence.Ordinal = count;
            count++;
            Occurrences.Add(occurrence);
        }
    }

    /// <summary>An image painted by an operator: the stream of an XObject, or the data of an inline image.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly struct ImageKey : IEquatable<ImageKey>
    {
        private readonly PdfImageOccurrence _occurrence;
        private readonly int _hashCode;

        public ImageKey(PdfImageOccurrence occurrence)
        {
            _occurrence = occurrence;
            var hash = new HashCode();
            hash.Add(occurrence.OperationIndex);
            if (occurrence.Stream is { } stream)
            {
                hash.Add(RuntimeHelpers.GetHashCode(stream));
            }
            else
            {
                hash.AddBytes(occurrence.EncodedData.Span);
            }

            _hashCode = hash.ToHashCode();
        }

        public bool Equals(ImageKey other)
            => _hashCode == other._hashCode
            && _occurrence.OperationIndex == other._occurrence.OperationIndex
            && _occurrence.IsSameImage(other._occurrence.Stream, other._occurrence.Stream is null ? other._occurrence.EncodedData.Span : default);

        public override bool Equals([NotNullWhen(true)] object? obj) => obj is ImageKey other && Equals(other);

        public override int GetHashCode() => _hashCode;
    }
}
