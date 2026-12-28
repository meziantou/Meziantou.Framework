using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Pdf.Conformance;
using Meziantou.Framework.Pdf.Layout;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Rendering;
using Meziantou.Framework.Pdf.Rendering.Functions;
using Meziantou.Framework.Pdf.Signing;
using Meziantou.Framework.Pdf.Writing;

namespace Meziantou.Framework.Pdf.Fuzz;

public static partial class PdfFuzzTargets
{
    private static string[] ColorantTokens =>
    [
        "q", "Q", "g", "G", "rg", "RG", "k", "K", "cs", "CS", "sc", "SC", "scn", "SCN", "f", "S", "B", "n", "re", "m", "l", "BT", "ET", "Tr", "Tj", "Do", "sh", "gs", "BI", "ID", "EI",
        "/DeviceGray", "/DeviceRGB", "/DeviceCMYK", "/Pattern", "/Spot", "/Im", "/Fm", "0", "1", "0.5", "(a)", "[(a)]",
    ];

    private static string[] FlowTextTokens => ["\u00AD", "\u2028", "\u2029", "\u0085", "\f", "\v", "\r\n", "\n", " ", "\t", "\u200B", "\u3000", "hyph\u00ADen", "-"];

    private static IEnumerable<(string Name, byte[] Data)> GetPdfSeeds() => GetSeeds(".pdf");

    private static string[] ElectronicInvoiceTokens =>
    [
        "factur-x.xml", "xrechnung.xml", "zugferd-invoice.xml", "ZUGFeRD-invoice.xml", "/AF", "/AFRelationship", "/Alternative", "/Data", "/Source", "/EmbeddedFiles", "/Filespec", "/EF", "/UF", "/F",
        "urn:factur-x:pdfa:CrossIndustryDocument:invoice:1p0#", "urn:zugferd:pdfa:CrossIndustryDocument:invoice:2p0#", "urn:ferd:pdfa:CrossIndustryDocument:invoice:1p0#",
        "fx:DocumentType", "fx:DocumentFileName", "fx:Version", "fx:ConformanceLevel", "INVOICE", "MINIMUM", "BASIC WL", "BASIC", "EN 16931", "COMFORT", "EXTENDED", "XRECHNUNG",
        "GuidelineSpecifiedDocumentContextParameter", "<ram:ID>", "</ram:ID>", "urn:cen.eu:en16931:2017", "urn:factur-x.eu:1p0:minimum", "urn:ferd:", "<!DOCTYPE", "&#xD;",
    ];

    /// <summary>The input is a PDF file: the linearized file does not depend on the memory it is made with.</summary>
    [FuzzTarget("pdf-linearization", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetPdfSeeds))]
    [FuzzDictionary(nameof(PdfTokens))]
    internal static void Linearization(ReadOnlySpan<byte> data)
    {
        try
        {
            var document = PdfDocument.Open(data.ToArray(), ReadOptions);
            byte[] expected;
            try
            {
                expected = document.ToByteArray(new PdfSaveOptions { Linearize = true });
            }
            catch (InvalidOperationException)
            {
                return;
            }

            foreach (var length in new[] { 0, 1000 })
            {
                var actual = document.ToByteArray(new PdfSaveOptions { Linearize = true, MaxLinearizedBufferLength = length });
                FuzzAssert.True(expected.AsSpan().SequenceEqual(actual), "The linearized file depends on the memory it is made with");
            }
        }
        catch (PdfException)
        {
        }
    }

    /// <summary>The input is a PDF file: the fields of its form that are left when it is flattened are signed signature fields.</summary>
    [FuzzTarget("pdf-form-flattening", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetPdfSeeds))]
    [FuzzDictionary(nameof(PdfTokens))]
    internal static void FormFlattening(ReadOnlySpan<byte> data)
    {
        try
        {
            var document = PdfDocument.Open(data.ToArray(), ReadOptions);
            document.Form.Flatten();
            foreach (var field in document.Form.GetFields())
            {
                FuzzAssert.True(field is PdfSignatureField { IsSigned: true }, "A field that is not signed is left in a flattened form");
            }
        }
        catch (PdfException)
        {
        }
        catch (ArgumentException)
        {
            // A value that the font of its field does not have
        }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("No object number", StringComparison.Ordinal))
        {
        }
    }

    /// <summary>
    /// The input is a PDF file: it has no modification compared with itself, and an update that replaces the content of a
    /// page, by another content or by the null object, is a modification that no certification allows; so is an annotation
    /// that a new document security store references.
    /// </summary>
    [FuzzTarget("pdf-modifications", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetPdfSeeds))]
    [FuzzDictionary(nameof(PdfTokens))]
    internal static void Modifications(ReadOnlySpan<byte> data)
    {
        try
        {
            var file = data.ToArray();
            var signed = PdfDocument.Open(file, ReadOptions);
            FuzzAssert.Equal(0, PdfModificationAnalyzer.Compare(signed, PdfDocument.Open(file, ReadOptions)).Count, "A document is modified compared with itself");
            foreach (var page in signed.Pages)
            {
                if (page.Dictionary[PdfNames.Contents] is not PdfReference { Generation: 0 } contents || contents.Resolve() is not PdfStream || signed.Trailer[PdfNames.Root] is not PdfReference root || root.ObjectNumber == contents.ObjectNumber)
                    continue;

                foreach (var replacement in new[] { "null", "<< /Type /XRef /Length 1 >>\nstream\nn\nendstream" })
                {
                    var offset = file.Length + 1;
                    var body = string.Create(CultureInfo.InvariantCulture, $"\n{contents.ObjectNumber} 0 obj\n{replacement}\nendobj\n");
                    var xref = offset + Encoding.ASCII.GetByteCount(body) - 1;
                    var trailer = string.Create(CultureInfo.InvariantCulture, $"xref\n{contents.ObjectNumber} 1\n{offset:D10} 00000 n \ntrailer\n<< /Size 100000 /Root {root.ObjectNumber} {root.Generation} R /Prev {signed.Reader!.LastXrefOffset} >>\nstartxref\n{xref}\n%%EOF\n");
                    var current = PdfDocument.Open([.. file, .. Encoding.ASCII.GetBytes(body + trailer)], ReadOptions);

                    // A file that is repaired has no cross-reference sections to compare
                    if (signed.Reader.IsRepaired || current.Reader!.IsRepaired || current.Objects.GetEntry(contents.ObjectNumber) is not { } entry || entry.Offset != offset)
                        break;

                    // The page already has this content: the update changes nothing
                    if (contents.Resolve() is PdfStream { Dictionary.Count: 2 } content && content.Dictionary.GetName(PdfNames.Type)?.Value is "XRef" && content.EncodedData.Span.SequenceEqual("n"u8) && current.Objects.Resolve(entry.Reference) is PdfStream)
                        continue;

                    var modification = PdfModificationAnalyzer.Compare(signed, current).Find(item => item.ObjectNumber == contents.ObjectNumber);
                    FuzzAssert.True(modification is not null, "The content of a page is replaced, and the modification is not reported");
                    FuzzAssert.False(PdfModificationAnalyzer.IsPermitted(modification!, PdfCertificationLevel.FormFillingAndAnnotations, fieldLock: null), "The content of a page is replaced, and the modification is permitted");
                }

                // An update appends the object without an entry: it replaces the content only when the entry of the signed
                // revision does not locate the content (the last object of this number is read), and then it is reported
                var unlisted = string.Create(CultureInfo.InvariantCulture, $"\n{contents.ObjectNumber} 0 obj\nnull\nendobj\n");
                var update = string.Create(CultureInfo.InvariantCulture, $"xref\n0 1\n0000000000 65535 f \ntrailer\n<< /Size 100000 /Root {root.ObjectNumber} {root.Generation} R /Prev {signed.Reader!.LastXrefOffset} >>\nstartxref\n{file.Length + Encoding.ASCII.GetByteCount(unlisted)}\n%%EOF\n");
                var shadowed = PdfDocument.Open([.. file, .. Encoding.ASCII.GetBytes(unlisted + update)], ReadOptions);
                if (!signed.Reader.IsRepaired && !shadowed.Reader!.IsRepaired && shadowed.Objects.GetEntry(contents.ObjectNumber) is not null && shadowed.Objects.Resolve(shadowed.Objects.GetEntry(contents.ObjectNumber)!.Reference) is PdfNull)
                {
                    var modification = PdfModificationAnalyzer.Compare(signed, shadowed).Find(item => item.ObjectNumber == contents.ObjectNumber);
                    FuzzAssert.True(modification is not null, "An object appended without a cross-reference entry replaces the content of a page, and the modification is not reported");
                    FuzzAssert.False(PdfModificationAnalyzer.IsPermitted(modification!, PdfCertificationLevel.FormFillingAndAnnotations, fieldLock: null), "An object appended without a cross-reference entry replaces the content of a page, and the modification is permitted");
                }

                // An update redefines the content with another generation: the references to the signed object resolve to
                // the null object, and the signed object is reported as removed
                var regenerated = string.Create(CultureInfo.InvariantCulture, $"\n{contents.ObjectNumber} 1 obj\nnull\nendobj\n");
                var regeneratedUpdate = string.Create(CultureInfo.InvariantCulture, $"xref\n{contents.ObjectNumber} 1\n{file.Length + 1:D10} 00001 n \ntrailer\n<< /Size 100000 /Root {root.ObjectNumber} {root.Generation} R /Prev {signed.Reader.LastXrefOffset} >>\nstartxref\n{file.Length + Encoding.ASCII.GetByteCount(regenerated)}\n%%EOF\n");
                var removed = PdfDocument.Open([.. file, .. Encoding.ASCII.GetBytes(regenerated + regeneratedUpdate)], ReadOptions);
                if (!signed.Reader.IsRepaired && !removed.Reader!.IsRepaired && removed.Objects.GetEntry(contents.ObjectNumber) is { State: not IndirectObjectState.Free, Reference.Generation: 1 })
                {
                    var modification = PdfModificationAnalyzer.Compare(signed, removed).Find(item => item.ObjectNumber == contents.ObjectNumber && !item.IsNewObject);
                    FuzzAssert.True(modification is { Kind: PdfModificationKind.Other }, "An object of another generation replaces the content of a page, and the removal is not reported");
                }

                // An update whose trailer gives another catalog changes the document, although no entry changes
                var otherRoot = string.Create(CultureInfo.InvariantCulture, $"xref\n0 1\n0000000000 65535 f \ntrailer\n<< /Size 100000 /Root {page.Reference.ObjectNumber} {page.Reference.Generation} R /Prev {signed.Reader.LastXrefOffset} >>\nstartxref\n{file.Length}\n%%EOF\n");
                var rerooted = PdfDocument.Open([.. file, .. Encoding.ASCII.GetBytes(otherRoot)], ReadOptions);
                if (!signed.Reader.IsRepaired && !rerooted.Reader!.IsRepaired && rerooted.Trailer[PdfNames.Root] is PdfReference { } newRoot && newRoot.ObjectNumber != root.ObjectNumber)
                {
                    FuzzAssert.True(PdfModificationAnalyzer.Compare(signed, rerooted).Exists(item => item is { ObjectNumber: 0, Kind: PdfModificationKind.Other }), "An update gives another catalog, and the modification is not reported");
                }

                break;
            }

            AnnotationReferencedByValidationData(file, signed);
            UnlistedFieldAddedToTheForm(file, signed);
        }
        catch (PdfException)
        {
        }
        catch (InvalidOperationException ex) when (IsObjectNumberExhausted(ex))
        {
            // The file uses the highest object numbers: an update cannot add an object
        }
    }

    /// <summary>
    /// An update adds to the form a field that the signed revision has but its form does not (an object no one references):
    /// the field is new, and a certification that allows the filling of the form does not allow it.
    /// </summary>
    private static void UnlistedFieldAddedToTheForm(byte[] file, PdfDocument signed)
    {
        if (signed.Reader is not { IsRepaired: false })
            return;

        var listed = PdfSignatureFields.GetFields(signed).Where(field => field.Reference is not null).Select(field => field.Reference!.ObjectNumber).ToHashSet();
        int? unlisted = null;
        foreach (var entry in signed.Objects.Entries.Where(entry => entry.State is not IndirectObjectState.Free).Take(1000))
        {
            if (!listed.Contains(entry.Reference.ObjectNumber) && signed.Objects.Resolve(entry.Reference) is PdfDictionary dictionary && dictionary.GetName(PdfName.Create("FT")) is { Value: not "Sig" } && dictionary[PdfNames.Parent] is null)
            {
                unlisted = entry.Reference.ObjectNumber;
                break;
            }
        }

        if (unlisted is not { } number)
            return;

        var changed = PdfDocument.Open(file, ReadOptions);
        if (changed.Catalog.GetResolved(PdfNames.AcroForm) is not PdfDictionary form || form.GetResolved(PdfName.Create("Fields")) is not PdfArray fields || changed.Objects.GetEntry(number) is not { } changedEntry)
            return;

        fields.Add(changedEntry.Reference);
        using var stream = new MemoryStream();
        changed.SaveIncremental(stream);
        var current = PdfDocument.Open(stream.ToArray(), ReadOptions);
        if (current.Reader is not { IsRepaired: false })
            return;

        var modifications = PdfModificationAnalyzer.Compare(signed, current);
        FuzzAssert.False(modifications.TrueForAll(modification => PdfModificationAnalyzer.IsPermitted(modification, PdfCertificationLevel.FormFilling, fieldLock: null)), "A field of the signed revision that its form does not have is added to the form, and the modification is permitted as the filling of a form");
    }

    /// <summary>
    /// An update adds an annotation to the first page, and references it from a new document security store: the
    /// annotation is not validation data, and a certification that forbids changes does not allow it.
    /// </summary>
    private static void AnnotationReferencedByValidationData(byte[] file, PdfDocument signed)
    {
        if (signed.Reader is not { IsRepaired: false } || signed.Pages.Count == 0)
            return;

        var changed = PdfDocument.Open(file, ReadOptions);
        PdfReference annotation;
        try
        {
            annotation = changed.Objects.Add(new PdfDictionary
            {
                [PdfNames.Type] = PdfNames.Annot,
                [PdfNames.Subtype] = PdfName.Create("Square"),
                [PdfNames.Rect] = PdfArray.FromNumbers(0, 0, 100, 100),
            });
            changed.Catalog[PdfName.Create("DSS")] = changed.Objects.Add(new PdfDictionary { [PdfName.Create("Certs")] = new PdfArray(annotation), [PdfName.Create("Foo")] = annotation });
        }
        catch (InvalidOperationException ex) when (IsObjectNumberExhausted(ex))
        {
            // The file uses the highest object numbers: no object can be added
            return;
        }

        var page = changed.Pages[0].Dictionary;
        if (page.GetResolved(PdfNames.Annots) is PdfArray annotations)
        {
            annotations.Add(annotation);
        }
        else
        {
            page[PdfNames.Annots] = new PdfArray(annotation);
        }

        using var stream = new MemoryStream();
        changed.SaveIncremental(stream);
        var current = PdfDocument.Open(stream.ToArray(), ReadOptions);
        if (current.Reader is not { IsRepaired: false })
            return;

        var modification = PdfModificationAnalyzer.Compare(signed, current).Find(item => item.ObjectNumber == annotation.ObjectNumber);
        FuzzAssert.True(modification is not null, "A new annotation is not reported");
        FuzzAssert.True(modification.Kind is not PdfModificationKind.ValidationData, "An annotation that the document security store references is validation data");
        FuzzAssert.False(PdfModificationAnalyzer.IsPermitted(modification, PdfCertificationLevel.NoChanges, fieldLock: null), "An annotation that the document security store references is permitted by a certification that forbids changes");
    }

    /// <summary>The input is a PDF file: the checks of every conformance level throw no exception, and a document converted to PDF/A is saved.</summary>
    [FuzzTarget("pdf-pdfa-validation", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetPdfSeeds))]
    [FuzzDictionary(nameof(PdfTokens))]
    internal static void PdfAValidation(ReadOnlySpan<byte> data)
    {
        try
        {
            var document = PdfDocument.Open(data.ToArray(), ReadOptions);
            foreach (var conformance in new[] { PdfAConformance.PdfA1B, PdfAConformance.PdfA2B, PdfAConformance.PdfA4, PdfAConformance.PdfA4E })
            {
                document.PdfAConformance = conformance;
                var errors = ConformanceWriter.Validate(document);
                FuzzAssert.Equal(errors.Count, errors.Distinct(StringComparer.Ordinal).Count(), "An error is reported twice");
            }

            document.PdfAConformance = PdfAConformance.None;
            if (document.ConvertToPdfA(PdfAConformance.PdfA2B).Succeeded)
            {
                var read = PdfDocument.Open(document.ToByteArray(), ReadOptions);
                if (read.OptionalContent.DefaultConfiguration is { } configuration)
                {
                    FuzzAssert.False(string.IsNullOrWhiteSpace(configuration.Name), "The default configuration of the optional content has no name");
                }
            }
        }
        catch (PdfException)
        {
        }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("No object number", StringComparison.Ordinal))
        {
        }
    }

    /// <summary>The input is the number of levels of an outline, then the number of items of each level: reading the outline and saving the document loses no item.</summary>
    [FuzzTarget("pdf-outline-limits")]
    [FuzzSeedSource(nameof(GetOutlineLimitSeeds))]
    internal static void OutlineLimits(ReadOnlySpan<byte> data)
    {
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A5);
        var root = new PdfDictionary { [PdfNames.Type] = PdfNames.Outlines };
        var parent = (Dictionary: root, Reference: document.Objects.Add(root));
        document.Catalog[PdfNames.Outlines] = parent.Reference;
        var levels = FuzzReader.ReadByte(ref data);
        for (var level = 0; level < levels; level++)
        {
            var value = FuzzReader.ReadByte(ref data);
            var count = 1 + (value % 4);
            var items = new List<(PdfDictionary Dictionary, PdfReference Reference)>();
            for (var i = 0; i < count; i++)
            {
                var item = new PdfDictionary { [PdfNames.Title] = PdfString.FromText("Item"), [PdfNames.Parent] = parent.Reference };
                items.Add((item, document.Objects.Add(item)));
                if (i > 0)
                {
                    item[PdfNames.Prev] = items[i - 1].Reference;
                    items[i - 1].Dictionary[PdfNames.Next] = items[i].Reference;
                }
            }

            parent.Dictionary[PdfNames.First] = items[0].Reference;
            parent.Dictionary[PdfNames.Last] = items[^1].Reference;
            parent.Dictionary[PdfNames.Count] = PdfInteger.Get(count);
            parent = items[(value / 4) % count];
        }

        var expected = CountItems(root);
        _ = document.Outlines.Count;
        var read = PdfDocument.Open(document.ToByteArray());
        FuzzAssert.Equal(expected, read.Catalog.Get<PdfDictionary>(PdfNames.Outlines) is { } saved ? CountItems(saved) : 0, "The saved outline lost items");

        static int CountItems(PdfDictionary root)
        {
            var count = 0;
            var pending = new Stack<PdfDictionary>();
            pending.Push(root);
            while (pending.TryPop(out var node))
            {
                PdfDictionary? last = null;
                for (var item = node.Get<PdfDictionary>(PdfNames.First); item is not null; item = item.Get<PdfDictionary>(PdfNames.Next))
                {
                    FuzzAssert.True(ReferenceEquals(item.Get<PdfDictionary>(PdfNames.Prev), last), "An outline item does not follow the previous one");
                    FuzzAssert.True(ReferenceEquals(item.Get<PdfDictionary>(PdfNames.Parent), node), "An outline item is not in its parent");
                    last = item;
                    count++;
                    pending.Push(item);
                }

                FuzzAssert.True(ReferenceEquals(node.Get<PdfDictionary>(PdfNames.Last), last), "The last item of a level is not its last item");
            }

            return count;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetOutlineLimitSeeds()
    {
        yield return ("flat", [1, 3]);
        yield return ("deep", [100, .. Enumerable.Repeat((byte)5, 100)]);
        yield return ("limit", [65]);
        yield return ("over-limit", [66, .. Enumerable.Repeat((byte)7, 66)]);
        yield return ("empty", [0]);
    }

    /// <summary>
    /// The input is functions, each made of the previous ones: the last one is read with a work in proportion to the
    /// number of functions, and its outputs are numbers.
    /// </summary>
    [FuzzTarget("pdf-functions")]
    [FuzzSeedSource(nameof(GetFunctionSeeds))]
    internal static void Functions(ReadOnlySpan<byte> data)
    {
        var document = new PdfDocument();
        var functions = new List<PdfReference> { document.Objects.Add(new PdfDictionary { [PdfName.Create("FunctionType")] = PdfInteger.Get(2), [PdfName.Create("Domain")] = PdfArray.FromNumbers(0, 1), [PdfNames.N] = PdfInteger.Get(1) }) };
        while (data.Length > 0 && functions.Count < 200)
        {
            var kind = FuzzReader.ReadByte(ref data);
            var count = 1 + (FuzzReader.ReadByte(ref data) % 8);
            var items = new PdfArray();
            for (var i = 0; i < count; i++)
            {
                items.Add(functions[^(1 + (FuzzReader.ReadByte(ref data) % functions.Count))]);
            }

            functions.Add(document.Objects.Add(kind % 8 == 0 ? items : new PdfDictionary
            {
                [PdfName.Create("FunctionType")] = PdfInteger.Get(3),
                [PdfName.Create("Domain")] = PdfArray.FromNumbers(0, 1),
                [PdfName.Create("Functions")] = items,
                [PdfName.Create("Bounds")] = PdfArray.FromNumbers([.. Enumerable.Range(1, count - 1).Select(i => (double)i / count)]),
            }));
        }

        using var cache = new RenderCache(new PdfRenderOptions { UseSystemFonts = false, MaxOperations = 10_000 });
        Span<double> outputs = stackalloc double[RenderFunction.MaxComponents];
        foreach (var reference in functions)
        {
            try
            {
                var function = cache.GetFunction(reference);
                FuzzAssert.True(ReferenceEquals(function, cache.GetFunction(reference)), "A function is read twice");
                foreach (var input in new[] { 0, 0.3, 1 })
                {
                    function.Evaluate([input], outputs[..Math.Min(function.OutputCount, outputs.Length)]);
                    FuzzAssert.True(double.IsFinite(outputs[0]), "The output of a function is not a number");
                }
            }
            catch (InvalidPdfContentException)
            {
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetFunctionSeeds()
    {
        // Each function refers several times to the previous one
        yield return ("shared", [.. Enumerable.Range(0, 14).SelectMany(_ => new byte[] { 1, 7, 0, 0, 0, 0, 0, 0, 0, 0 })]);
        yield return ("chain", [.. Enumerable.Range(0, 150).SelectMany(_ => new byte[] { 1, 0, 0 })]);
        yield return ("arrays", [.. Enumerable.Range(0, 14).SelectMany(_ => new byte[] { 0, 1, 0, 0 })]);
        yield return ("array-of-stitching", [1, 1, 0, 0, 0, 2, 0, 0, 1]);
    }

    /// <summary>The input is a width, the size of a run, then a text: its lines have its characters, without those of the breaks, and a soft hyphen is shown at the end of a line only.</summary>
    [FuzzTarget("pdf-flow-text")]
    [FuzzSeedSource(nameof(GetFlowTextSeeds))]
    [FuzzDictionary(nameof(FlowTextTokens))]
    internal static void FlowTextBreaks(byte widthByte, byte runLengthByte, ReadOnlySpan<byte> data)
    {
        var width = 1 + widthByte;
        var runLength = 1 + (runLengthByte % 16);
        var text = GetEncodableText(data);
        FlowRun[] runs = [.. text.Chunk(runLength).Select(chunk => new FlowRun(new string(chunk), Style: null, Link: null))];
        var font = PdfFont.GetStandardFont(PdfStandardFont.Helvetica);

        var lines = FlowText.Break(runs, _ => (font, 10, PdfColor.Black), width, 1.2);

        var shown = new StringBuilder();
        foreach (var line in lines)
        {
            var lineText = string.Concat(line.Fragments.Select(fragment => fragment.Text));
            FuzzAssert.False(lineText.AsSpan().ContainsAny(PdfTextWrapper.SoftHyphen, PdfTextWrapper.ZeroWidthSpace, '\t') || lineText.Any(PdfTextWrapper.IsMandatoryBreak), "A character of a break is shown");
            shown.Append(lineText);
        }

        FuzzAssert.Equal(Normalize(text), Normalize(shown.ToString()), "The lines do not have the characters of the text");
        FuzzAssert.True(lines.Count > 0 && lines[^1].EndsParagraph, "The last line does not end the paragraph");

        static string Normalize(string text) => new([.. text.Where(c => c is not ('-' or PdfTextWrapper.SoftHyphen) && !PdfTextWrapper.IsSpace(c) && !PdfTextWrapper.IsMandatoryBreak(c))]);
    }

    /// <summary>The input is a width, a height, then the texts of the cells of a table: the table is drawn on a bounded number of pages.</summary>
    [FuzzTarget("pdf-table-drawing")]
    [FuzzSeedSource(nameof(GetFlowTextSeeds))]
    [FuzzDictionary(nameof(FlowTextTokens))]
    internal static void TableDrawing(byte widthByte, byte heightByte, ReadOnlySpan<byte> data)
    {
        var width = 20 + widthByte;
        var height = 12 + (heightByte % 64);
        var text = GetEncodableText(data);
        if (text.Length > 256)
            return;

        var table = new PdfTable(new PdfTableColumn(), new PdfTableColumn()) { CellPadding = 0, FontSize = 10 };
        foreach (var row in text.Chunk(32))
        {
            table.AddRow(new string(row[..(row.Length / 2)]), new string(row[(row.Length / 2)..]));
        }

        var document = new PdfDocument();
        PdfTableDrawResult? result = null;
        var pages = 0;
        do
        {
            FuzzAssert.True(pages++ < 2000, "The table is drawn on an unbounded number of pages");
            var builder = document.Pages.Add(PdfSize.A4).CreateContentBuilder();
            result = builder.DrawTable(table, new PdfRectangle(0, 0, width, height), result);
            builder.Complete();
        }
        while (!result.IsComplete);
    }

    // The characters of the standard font, and those of the breaks: the others are an argument error of the caller
    private static string GetEncodableText(ReadOnlySpan<byte> data)
    {
        var font = PdfFont.GetStandardFont(PdfStandardFont.Helvetica);
        return new string([.. FuzzText.Decode(data).Take(1000).Where(c => c is PdfTextWrapper.SoftHyphen or PdfTextWrapper.ZeroWidthSpace or '\t' || PdfTextWrapper.IsMandatoryBreak(c) || (c >= ' ' && font.CanEncode(c.ToString())))]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetFlowTextSeeds()
    {
        yield return ("soft-hyphens", [30, 20, .. "hyph\u00ADen\u00ADation"u8]);
        yield return ("separators", [100, 3, .. "a\u2028b\fc\vd\u0085e\u2029"u8]);
        yield return ("blank-lines", [80, 0, .. "\n\nHello\n\nworld\n"u8]);
        yield return ("lines", [200, 5, .. "a\r\nb\rc\nd e f"u8]);
        yield return ("zero-width-spaces", [30, 7, .. "path/\u200Bto/\u200Bfile\ta\tb"u8]);
        yield return ("narrow", [0, 0, .. "narrow\u00ADwords- and\u00AD "u8]);
    }

    /// <summary>The input is a content stream: the colors it does not paint with do not change its colorants.</summary>
    [FuzzTarget("pdf-colorants")]
    [FuzzSeedSource(nameof(GetColorantSeeds))]
    [FuzzDictionary(nameof(ColorantTokens))]
    internal static void Colorants(ReadOnlySpan<byte> data)
    {
        if (data.Length > 4096)
            return;

        try
        {
            var expected = GetColorants(data.ToArray());
            foreach (var prefix in new[] { "1 0 0 0 k 1 0 0 rg /Spot cs 1 scn 0 g 0 1 0 0 K 0 G\n", "q 1 0 0 0 k 0 1 0 0 K Q\n", "1 0 0 0 k 0 0 10 10 re n 0 g\n" })
            {
                var actual = GetColorants([.. Encoding.ASCII.GetBytes(prefix), .. data]);
                FuzzAssert.True(expected.Colorants.SequenceEqual(actual.Colorants), "A color that is not painted changes the colorants");
                FuzzAssert.True(expected.ColorSpaces.SequenceEqual(actual.ColorSpaces), "A color that is not painted changes the color spaces");
                FuzzAssert.False(actual.IsTruncated, "A short content is not read as a whole");
            }
        }
        catch (PdfException)
        {
        }

        static PdfColorantUsage GetColorants(byte[] content)
        {
            var document = new PdfDocument();
            var page = document.Pages.Add(PdfSize.A5);
            var function = new PdfDictionary { [PdfName.Create("FunctionType")] = PdfInteger.Get(2), [PdfName.Create("Domain")] = PdfArray.FromNumbers(0, 1), [PdfName.Create("C0")] = PdfArray.FromNumbers(0, 0, 0, 0), [PdfName.Create("C1")] = PdfArray.FromNumbers(0, 1, 1, 0), [PdfNames.N] = PdfInteger.Get(1) };
            var spot = new PdfArray(PdfName.Create("Separation"), PdfName.Create("Gold"), PdfNames.DeviceCMYK, function);
            var image = document.Objects.Add(new PdfStream(new PdfDictionary { [PdfNames.Subtype] = PdfName.Create("Image"), [PdfNames.ColorSpace] = PdfName.Create("Spot") }, [0]));
            var form = document.Objects.Add(new PdfStream(new PdfDictionary { [PdfNames.Subtype] = PdfNames.Form }, "0 0 10 10 re f"u8));
            page.Dictionary[PdfNames.Resources] = new PdfDictionary
            {
                [PdfNames.ColorSpace] = new PdfDictionary { [PdfName.Create("Spot")] = spot },
                [PdfNames.XObject] = new PdfDictionary { [PdfName.Create("Im")] = image, [PdfName.Create("Fm")] = form },
            };
            page.Dictionary[PdfNames.Contents] = document.Objects.Add(new PdfStream(new PdfDictionary(), content));
            return PdfSeparations.GetColorants(page);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetColorantSeeds()
    {
        yield return ("default", "0 0 10 10 re f"u8.ToArray());
        yield return ("unused", "1 0 0 0 k 0 0 0 0 k 0 0 10 10 re f"u8.ToArray());
        yield return ("selected", "0 0 0 0 k 0 1 0 0 sc 0 0 10 10 re f"u8.ToArray());
        yield return ("restored", "/DeviceCMYK cs q /DeviceGray cs Q 0 1 0 0 sc 0 0 10 10 re f"u8.ToArray());
        yield return ("objects", "/Im Do 1 0 0 rg /Fm Do BT 1 Tr (a) Tj ET /Spot cs 1 scn 0 0 m 1 1 l B"u8.ToArray());
    }

    /// <summary>The input is integers: the properties of a document keep the values they accept.</summary>
    [FuzzTarget("pdf-values")]
    [FuzzSeedSource(nameof(GetValueSeeds))]
    internal static void Values(ReadOnlySpan<byte> data)
    {
        var numbers = new List<int>();
        while (data.Length > 0 && numbers.Count < 64)
        {
            var kind = FuzzReader.ReadByte(ref data);
            numbers.Add(kind switch
            {
                255 => int.MaxValue,
                254 => int.MinValue,
                253 => int.MaxValue - 1,
                _ => kind,
            });
        }

        var document = new PdfDocument();
        var portfolio = document.CreatePortfolio();
        for (var i = 0; i < numbers.Count; i++)
        {
            var field = portfolio.AddField("key" + (numbers[i] % 16).ToString(CultureInfo.InvariantCulture), "Field");
            FuzzAssert.Equal(field.Key, portfolio.Fields[^1].Key, "A field that is added is not the last one");
            field.Order = numbers[i] == 0 ? null : numbers[i];
        }

        var ranges = numbers.Where(number => number >= 0).Chunk(2).Where(pair => pair.Length == 2).Select(pair => (Math.Min(pair[0], pair[1]), Math.Max(pair[0], pair[1]))).ToList();
        document.ViewerPreferences.PrintPageRanges = ranges;
        FuzzAssert.True(ranges.SequenceEqual(document.ViewerPreferences.PrintPageRanges), "The page ranges to print are not those that were set");

        var dashes = numbers.Select(number => Math.Abs((double)number)).ToArray();
        if (dashes.Any(dash => dash > 0))
        {
            var border = document.Pages.Add(PdfSize.A5).Annotations.AddNote(new PdfPoint(0, 0), "Note").Border;
            border.DashPattern = dashes;
            FuzzAssert.True(dashes.SequenceEqual(border.DashPattern), "The dashes of a border are not those that were set");
        }

        var positions = numbers.Select(number => number / 255d).ToArray();
        if (positions.Length >= 2)
        {
            var isOrdered = positions.Zip(positions.Skip(1)).All(pair => pair.First <= pair.Second);
            var created = true;
            try
            {
                _ = PdfFunction.Gradient([.. positions.Select(position => (position, PdfColor.Black))]);
            }
            catch (ArgumentException)
            {
                created = false;
            }

            FuzzAssert.Equal(isOrdered, created, "The stops of a gradient are not checked");

            // Stops closer than the decimals of the file, as the ones of the hard stops of a gradient
            (double Position, PdfColor Color)[] stops = [(0, PdfColor.Black), .. numbers.Select(number => Math.Min(1, ((number & 12) / 12d) + ((number & 3) * 1e-7))).Order().Select(position => (position, PdfColor.White)), (1, PdfColor.Black)];
            var shading = (PdfDictionary)PdfShading.Axial(PdfDeviceColorSpace.Gray, 0, 0, 1, 0, PdfFunction.Gradient(stops)).GetReference(document).Resolve();
            var previous = 0d;
            foreach (var bound in shading.Get<PdfDictionary>(PdfName.Create("Function"))!.Get<PdfArray>(PdfName.Create("Bounds"))!.Append(PdfInteger.Get(1)))
            {
                var written = double.Parse(PdfNumberFormatter.Format(((PdfNumber)bound).DoubleValue), CultureInfo.InvariantCulture);
                FuzzAssert.True(written > previous, "The bounds of a function do not increase in the file");
                previous = written;
            }

            try
            {
                _ = PdfShading.LatticeMesh(PdfDeviceColorSpace.Gray, numbers[0], []);
                FuzzAssert.True(false, "A mesh without vertices is created");
            }
            catch (ArgumentException)
            {
            }
        }
    }

    /// <summary>The input is numbers: a line whose dashes have these lengths, at several scales, is rendered.</summary>
    [FuzzTarget("pdf-dashes")]
    [FuzzSeedSource(nameof(GetValueSeeds))]
    internal static void Dashes(ReadOnlySpan<byte> data)
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(new PdfSize(10, 10));
        var content = new StringBuilder();
        content.Append('[');
        foreach (var value in data[..Math.Min(data.Length, 8)])
        {
            // The lengths are close to the shortest pattern of a pen
            content.Append(CultureInfo.InvariantCulture, $"{value / 100_000d:0.#######} ");
        }

        content.Append("] 0 d 0 5 m 0.5 5 l S 0.1 0 0 0.1 0 0 cm 0 50 m 1 50 l S 100 0 0 100 0 0 cm 0 0.5 m 0.05 0.5 l S");
        page.Dictionary[PdfNames.Contents] = document.Objects.Add(new PdfStream(new PdfDictionary(), Encoding.ASCII.GetBytes(content.ToString())));
        foreach (var dpi in new[] { 18, 300 })
        {
            using var image = PdfRenderer.RenderPage(page, new PdfRenderOptions { Dpi = dpi, UseSystemFonts = false });
        }
    }

    /// <summary>
    /// The input is a byte per optional content group of two documents: its state, and the base state of their
    /// configuration. The groups of the pages that are imported into another document keep their state.
    /// </summary>
    [FuzzTarget("pdf-optional-content-import")]
    [FuzzSeedSource(nameof(GetValueSeeds))]
    internal static void OptionalContentImport(ReadOnlySpan<byte> data)
    {
        if (data.Length is 0 or > 16)
            return;

        var target = new PdfDocument();
        if (data[0] % 2 == 0)
        {
            target.OptionalContent.AddGroup("own", visible: data[0] % 4 == 0);
        }

        var expected = target.OptionalContent.Groups.Select(group => (group.Name, group.IsVisible)).ToList();
        for (var i = 0; i < 2; i++)
        {
            var source = new PdfDocument();
            var page = source.Pages.Add(PdfSize.A5);
            var properties = new PdfDictionary();
            foreach (var value in data)
            {
                var group = source.OptionalContent.AddGroup("group" + value.ToString(CultureInfo.InvariantCulture));
                properties[PdfName.Create("P" + properties.Count.ToString(CultureInfo.InvariantCulture))] = group.Reference;
                source.OptionalContent.DefaultConfiguration!.BaseState = (PdfOptionalContentBaseState)(data[0] % 2);
                group.IsVisible = ((value >> i) & 1) == 0;
            }

            expected.AddRange(source.OptionalContent.Groups.Select(group => (group.Name, group.IsVisible)));
            page.Resources![PdfName.Create("Properties")] = properties;
            target.Pages.Add(page);
            target.Pages.Add(page);
        }

        FuzzAssert.True(expected.SequenceEqual(target.OptionalContent.Groups.Select(group => (group.Name, group.IsVisible))), "The optional content groups of imported pages do not keep their state");
        var order = target.OptionalContent.DefaultConfiguration!.Dictionary.Get<PdfArray>(PdfName.Create("Order"));
        FuzzAssert.Equal(expected.Count, order?.Count ?? 0, "The order does not have the optional content groups");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetValueSeeds()
    {
        yield return ("ordered", [0, 64, 128, 255]);
        yield return ("largest", [255, 255, 0, 253]);
        yield return ("reversed", [200, 50]);
        yield return ("smallest", [254, 1]);
        yield return ("small-dashes", [30, 30]);
        yield return ("odd", [1, 30, 48]);
        yield return ("hard-stops", [0, 4, 4, 5, 6, 8, 12, 12, 13]);
    }

    /// <summary>
    /// The input is a PDF file: reading its electronic invoice throws no exception, and the XML of the invoice found,
    /// attached to a new document, is read back with the same content, profile, version and relationship.
    /// </summary>
    [FuzzTarget("pdf-electronic-invoice", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetElectronicInvoiceSeeds))]
    [FuzzDictionary(nameof(PdfTokens))]
    [FuzzDictionary(nameof(ElectronicInvoiceTokens))]
    internal static void ElectronicInvoice(ReadOnlySpan<byte> data)
    {
        PdfElectronicInvoice invoice;
        byte[] xml;
        try
        {
            var document = PdfDocument.Open(data.ToArray(), ReadOptions);
            if (document.GetElectronicInvoice() is not { } found)
                return;

            invoice = found;
            xml = invoice.GetData();
        }
        catch (PdfException)
        {
            return;
        }

        FuzzAssert.True(invoice.ConformanceLevel is null || invoice.ConformanceLevel.Length > 0, "The conformance level is empty");
        FuzzAssert.True(invoice.Standard != PdfElectronicInvoiceStandard.Zugferd10 || invoice.Profile is null, "A ZUGFeRD 1.0 invoice has a profile of Factur-X");

        // The values a save writes back unchanged: a version of printable ASCII, and the relationships Factur-X allows
        var profile = invoice.Profile ?? PdfElectronicInvoiceProfile.EN16931;
        var version = invoice.Version is { Length: > 0 } value && value.All(c => c is > ' ' and <= '~') ? value : "1.0";
        var relationship = invoice.Relationship is PdfAssociatedFileRelationship.Alternative or PdfAssociatedFileRelationship.Data or PdfAssociatedFileRelationship.Source ? invoice.Relationship : PdfAssociatedFileRelationship.Alternative;
        var target = new PdfDocument();
        target.Pages.Add(PdfSize.A4);
        target.AttachElectronicInvoice(xml, profile, new PdfElectronicInvoiceOptions { Version = version, Relationship = relationship });
        FuzzAssert.Equal(PdfAConformance.PdfA3B, target.PdfAConformance, "The document of the invoice is not PDF/A-3b");

        var read = PdfDocument.Open(target.ToByteArray(), ReadOptions).GetElectronicInvoice();
        FuzzAssert.True(read is not null, "The invoice attached to a document is not found");
        FuzzAssert.Equal(PdfElectronicInvoiceStandard.FacturX, read.Standard, "The standard of the attached invoice changed");
        FuzzAssert.Equal(profile, read.Profile, "The profile of the attached invoice changed");
        FuzzAssert.Equal(version, read.Version, "The version of the attached invoice changed");
        FuzzAssert.Equal(relationship, read.Relationship, "The relationship of the attached invoice changed");
        FuzzAssert.True(read.IsDeclaredInMetadata, "The attached invoice is not declared in the XMP metadata");
        FuzzAssert.True(read.GetData().AsSpan().SequenceEqual(xml), "The XML of the attached invoice changed");
    }

    /// <summary>The documents of every profile, without XMP metadata, and with the metadata of ZUGFeRD 1.0 and 2.0, then the PDF seeds.</summary>
    private static IEnumerable<(string Name, byte[] Data)> GetElectronicInvoiceSeeds()
    {
        static byte[] CreateXml(string guideline) => Encoding.UTF8.GetBytes(
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?><rsm:CrossIndustryInvoice xmlns:rsm=\"urn:un:unece:uncefact:data:standard:CrossIndustryInvoice:100\" xmlns:ram=\"urn:un:unece:uncefact:data:standard:ReusableAggregateBusinessInformationEntity:100\">"
            + "<rsm:ExchangedDocumentContext><ram:GuidelineSpecifiedDocumentContextParameter><ram:ID>" + guideline + "</ram:ID></ram:GuidelineSpecifiedDocumentContextParameter></rsm:ExchangedDocumentContext></rsm:CrossIndustryInvoice>");

        static PdfDocument CreateDocument()
        {
            var document = new PdfDocument();
            document.Pages.Add(PdfSize.A5);
            return document;
        }

        foreach (var profile in Enum.GetValues<PdfElectronicInvoiceProfile>())
        {
            var document = CreateDocument();
            document.AttachElectronicInvoice(CreateXml("urn:cen.eu:en16931:2017"), profile, new PdfElectronicInvoiceOptions { Relationship = profile == PdfElectronicInvoiceProfile.Minimum ? PdfAssociatedFileRelationship.Data : PdfAssociatedFileRelationship.Alternative });
            yield return ("electronic-invoice-" + profile.ToString().ToLowerInvariant(), document.ToByteArray(new PdfSaveOptions { CompressStreams = false }));
        }

        var withoutMetadata = CreateDocument();
        withoutMetadata.EmbeddedFiles.Add("factur-x.xml", CreateXml("urn:cen.eu:en16931:2017#compliant#urn:factur-x.eu:1p0:basic"), new PdfEmbeddedFileOptions { MimeType = "text/xml" });
        yield return ("electronic-invoice-without-metadata", withoutMetadata.ToByteArray(new PdfSaveOptions { CompressStreams = false }));

        foreach (var (name, ns, fileName, level) in new[]
        {
            ("zugferd10", "urn:ferd:pdfa:CrossIndustryDocument:invoice:1p0#", "ZUGFeRD-invoice.xml", "COMFORT"),
            ("zugferd20", "urn:zugferd:pdfa:CrossIndustryDocument:invoice:2p0#", "zugferd-invoice.xml", "EN 16931"),
        })
        {
            var document = CreateDocument();
            document.EmbeddedFiles.Add(fileName, CreateXml("urn:ferd:CrossIndustryDocument:invoice:1p0:comfort"));
            document.SetXmpMetadata(Encoding.UTF8.GetBytes(
                "<x:xmpmeta xmlns:x='adobe:ns:meta/'><rdf:RDF xmlns:rdf='http://www.w3.org/1999/02/22-rdf-syntax-ns#'><rdf:Description rdf:about='' xmlns:zf='" + ns + "' zf:DocumentType='INVOICE' zf:DocumentFileName='" + fileName + "' zf:Version='1.0'><zf:ConformanceLevel>" + level + "</zf:ConformanceLevel></rdf:Description></rdf:RDF></x:xmpmeta>"));
            yield return ("electronic-invoice-" + name, document.ToByteArray(new PdfSaveOptions { CompressStreams = false }));
        }

        // The packet compresses well: a small file holds enough levels to overflow the stack
        var deep = CreateDocument();
        deep.EmbeddedFiles.Add("factur-x.xml", CreateXml("urn:cen.eu:en16931:2017"), new PdfEmbeddedFileOptions { MimeType = "text/xml" });
        var packet = new PdfStream(new PdfDictionary { [PdfNames.Type] = PdfNames.Metadata, [PdfNames.Subtype] = PdfName.Create("XML") });
        packet.SetData(Encoding.UTF8.GetBytes("<x:xmpmeta xmlns:x='adobe:ns:meta/'><rdf:RDF xmlns:rdf='http://www.w3.org/1999/02/22-rdf-syntax-ns#'><rdf:Description rdf:about='' xmlns:fx='urn:factur-x:pdfa:CrossIndustryDocument:invoice:1p0#'>" + CreateNestedElements("fx:Version", 100_000) + "</rdf:Description></rdf:RDF></x:xmpmeta>"));
        deep.Catalog[PdfNames.Metadata] = deep.Objects.Add(packet);
        yield return ("electronic-invoice-deep-metadata", deep.ToByteArray());

        foreach (var seed in GetSeeds(".pdf"))
        {
            yield return seed;
        }
    }
}
