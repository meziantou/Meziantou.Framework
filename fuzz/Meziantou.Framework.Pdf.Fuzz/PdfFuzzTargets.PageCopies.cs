using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Fuzz;

public static partial class PdfFuzzTargets
{
    private static readonly PdfName IRTName = PdfName.Create("IRT");
    private static readonly PdfName StructElemName = PdfName.Create("StructElem");

    // A property, as the fields of the other files may not be initialized yet
    private static string[] PageCopyTokens => [.. PdfTokens, "/IRT", "/RT", "/Annot", "/Subtype", "/Text", "/Link", "/Widget", "/Popup", "/Rect", "/P", "/A", "/S", "/GoTo", "/SD", "/Fit", "/Dest", "/StructElem", "/StructTreeRoot", "/K", "/Next", "/Hide", "/T"];

    /// <summary>
    /// The input is a PDF file, whose first page is duplicated, then imported twice in another document. The copies have the
    /// text of the page; the duplicate shares no direct object with it; the replies of a copy are replies to its own
    /// annotations; and an imported page brings no other annotation, and nothing of the structure of its document.
    /// </summary>
    [FuzzTarget("pdf-page-copies", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetPageCopySeeds))]
    [FuzzDictionary(nameof(PageCopyTokens))]
    internal static void PageCopies(ReadOnlySpan<byte> data)
    {
        try
        {
            var document = PdfDocument.Open(data.ToArray(), ReadOptions);
            if (document.Pages.Count == 0)
                return;

            var source = document.Pages[0];
            var text = source.ExtractText();
            var target = new PdfDocument();
            CheckReplies(target.Pages.Add(source));
            CheckReplies(target.Pages.Add(source));
            var read = PdfDocument.Open(target.ToByteArray(), ReadOptions);
            FuzzAssert.False(read.IsRepaired, "The document with the imported pages is repaired when it is read back");
            FuzzAssert.True(read.Pages.Count == 2, $"The document has {read.Pages.Count} pages instead of 2");
            if (!UsesDocumentObject(source))
            {
                FuzzAssert.Equal(text, read.Pages[1].ExtractText(), "The imported page has another text");
            }


            // The page tree of an invalid file can have an annotation or an element of the structure as a page
            var pages = read.Pages.Select(page => page.Dictionary);
            var expected = read.Pages.SelectMany(page => GetAnnotations(page)).Concat(pages).ToHashSet(ReferenceEqualityComparer.Instance);
            foreach (var reference in read.Objects.GetReferences())
            {
                if (reference.Resolve() is not PdfDictionary dictionary || expected.Contains(dictionary))
                    continue;

                FuzzAssert.False(dictionary.IsType(PdfNames.Annot), "An imported annotation is on no page");
                FuzzAssert.False(dictionary.IsType(StructElemName) || dictionary.IsType(PdfNames.StructTreeRoot), "The structure of the source is imported");
            }

            var containers = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
            AddContainers(source, containers);
            var copy = document.Pages.Duplicate(0);
            CheckReplies(copy);
            FuzzAssert.Equal(text, copy.ExtractText(), "The duplicated page has another text");
            var copied = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
            AddContainers(copy, copied);
            FuzzAssert.False(copied.Overlaps(containers), "The duplicated page shares a direct object with the original");
        }
        catch (PdfException)
        {
        }
        catch (InvalidOperationException ex) when (IsObjectNumberExhausted(ex))
        {
            // The file uses the highest object numbers: no object can be added to it
        }

        static IEnumerable<PdfDictionary> GetAnnotations(PdfPage page)
        {
            if (page.Dictionary.Get<PdfArray>(PdfNames.Annots) is not { } annotations)
                yield break;

            for (var i = 0; i < annotations.Count; i++)
            {
                if (annotations.GetResolved(i) is PdfDictionary annotation)
                    yield return annotation;
            }
        }

        // An invalid file can have a page, an annotation or an element of the structure as a font: it is not imported
        static bool UsesDocumentObject(PdfPage page)
        {
            var pending = new Stack<PdfObject>();
            var visited = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
            pending.Push(page.GetInheritedValue(PdfNames.Resources) ?? PdfNull.Instance);
            pending.Push(page.Dictionary.GetResolved(PdfNames.Contents) ?? PdfNull.Instance);
            while (pending.TryPop(out var item))
            {
                var value = item is PdfReference reference ? reference.Resolve() : item;
                if (value is PdfReference next && visited.Add(value))
                {
                    pending.Push(next);
                }
                else if (value is PdfArray array && visited.Add(value))
                {
                    foreach (var child in array)
                    {
                        pending.Push(child);
                    }
                }

                var dictionary = value as PdfDictionary ?? (value as PdfStream)?.Dictionary;
                if (dictionary is null || !visited.Add(dictionary))
                    continue;

                if (value is PdfDictionary && (dictionary.IsType(PdfNames.Page) || dictionary.IsType(PdfNames.Pages) || dictionary.IsType(PdfNames.Annot) || dictionary.IsType(StructElemName) || dictionary.IsType(PdfNames.StructTreeRoot)
                    || (!dictionary.ContainsKey(PdfNames.Type) && (dictionary.ContainsKey(PdfNames.Rect) || dictionary.ContainsKey(PdfNames.P)))))
                    return true;

                foreach (var (_, child) in dictionary)
                {
                    pending.Push(child);
                }
            }

            return false;
        }

        static void CheckReplies(PdfPage page)
        {
            var annotations = GetAnnotations(page).ToHashSet(ReferenceEqualityComparer.Instance);
            foreach (var annotation in GetAnnotations(page))
            {
                FuzzAssert.True(!annotation.ContainsKey(IRTName) || (annotation.GetResolved(IRTName) is { } comment && annotations.Contains(comment)), "A copied reply is a reply to an annotation of another page");
            }
        }

        static void AddContainers(PdfPage page, HashSet<PdfObject> containers)
        {
            var pending = new Stack<PdfObject>();
            pending.Push(page.Dictionary);
            foreach (var annotation in GetAnnotations(page))
            {
                pending.Push(annotation);
            }

            while (pending.TryPop(out var item))
            {
                if (item is not (PdfDictionary or PdfArray) || !containers.Add(item))
                    continue;

                foreach (var child in item is PdfDictionary dictionary ? dictionary.Select(entry => entry.Value) : (PdfArray)item)
                {
                    pending.Push(child);
                }
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetPageCopySeeds()
    {
        foreach (var seed in GetPdfSeeds())
        {
            yield return seed;
        }

        yield return FuzzSeed.FromText(
            "replies",
            """
            %PDF-1.7
            1 0 obj << /Type /Catalog /Pages 2 0 R >> endobj
            2 0 obj << /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 100 100] >> endobj
            3 0 obj << /Type /Page /Parent 2 0 R /AA << /O << /S /Hide /T 4 0 R >> >> /Annots [6 0 R 5 0 R 4 0 R 7 0 R << /Type /Annot /Subtype /Text /Rect [0 0 9 9] /IRT 4 0 R >>] >> endobj
            4 0 obj << /Type /Annot /Subtype /Text /Rect [0 0 9 9] /P 3 0 R /BS << /W 1 /D [1 2] >> >> endobj
            5 0 obj << /Type /Annot /Subtype /Text /Rect [0 0 9 9] /IRT 4 0 R /RT /Group /P 3 0 R >> endobj
            6 0 obj << /Type /Annot /Subtype /Text /Rect [0 0 9 9] /IRT 5 0 R >> endobj
            7 0 obj << /Type /Annot /Subtype /Text /Rect [0 0 9 9] /IRT 8 0 R /RT /R >> endobj
            8 0 obj << /Type /Annot /Subtype /Widget /FT /Tx /Rect [0 0 9 9] >> endobj
            trailer << /Root 1 0 R >>
            """);
        yield return FuzzSeed.FromText(
            "structure",
            """
            %PDF-2.0
            1 0 obj << /Type /Catalog /Pages 2 0 R /StructTreeRoot 6 0 R >> endobj
            2 0 obj << /Type /Pages /Kids [3 0 R 5 0 R] /Count 2 /MediaBox [0 0 100 100] >> endobj
            3 0 obj << /Type /Page /Parent 2 0 R /Annots [4 0 R] >> endobj
            4 0 obj << /Type /Annot /Subtype /Link /Rect [0 0 9 9] /A << /S /GoTo /D [5 0 R /Fit] /SD [7 0 R /Fit] >> >> endobj
            5 0 obj << /Type /Page /Parent 2 0 R >> endobj
            6 0 obj << /Type /StructTreeRoot /K [7 0 R] >> endobj
            7 0 obj << /Type /StructElem /S /H1 /P 6 0 R /Pg 5 0 R >> endobj
            trailer << /Root 1 0 R >>
            """);
    }
}
