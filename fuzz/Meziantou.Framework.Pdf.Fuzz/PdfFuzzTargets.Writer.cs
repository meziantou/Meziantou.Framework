using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Writing;

namespace Meziantou.Framework.Pdf.Fuzz;

public static partial class PdfFuzzTargets
{
    /// <summary>
    /// The input is a PDF file, optimized with the changes that keep what the pages show: the metadata, the scripts and the
    /// thumbnails are removed, the layers are flattened, the resources and the objects that are not used are removed, and
    /// the streams are compressed. The first pages of the file saved have the pixels they have without these changes.
    /// </summary>
    [FuzzTarget("pdf-optimizer-rendering", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetOptimizerRenderingSeeds))]
    [FuzzDictionary(nameof(OptimizerRenderingTokens))]
    internal static void OptimizerRendering(ReadOnlySpan<byte> data)
    {
        var file = data.ToArray();
        try
        {
            var original = PdfDocument.Open(PdfDocument.Open(file, ReadOptions).ToByteArray(), ReadOptions);
            var document = PdfDocument.Open(file, ReadOptions);
            PdfOptimizer.Apply(PdfOptimizer.CreatePlan(document, new PdfOptimizationOptions
            {
                RemoveMetadata = true,
                RemoveJavaScript = true,
                RemovePageThumbnails = true,
                FlattenOptionalContent = !HasContentOfUnknownResources(original),
                PruneUnusedResources = true,
                PruneUnreachableObjects = true,
                CompressStreams = true,
                AllowSignatureInvalidation = true,
            }));
            var optimized = PdfDocument.Open(document.ToByteArray(), ReadOptions);
            FuzzAssert.Equal(original.Pages.Count, optimized.Pages.Count, "The optimizer changed the number of pages");
            for (var i = 0; i < Math.Min(2, original.Pages.Count); i++)
            {
                using var before = Rendering.PdfRenderer.RenderPage(original.Pages[i], RenderOptions);
                using var after = Rendering.PdfRenderer.RenderPage(optimized.Pages[i], RenderOptions);
                CheckSamePixels(before, after, "The optimizer");
            }
        }
        catch (PdfException)
        {
        }
        catch (InvalidOperationException ex) when (IsObjectNumberExhausted(ex))
        {
            // The file uses the highest object numbers: no object can be added
        }
    }

    /// <summary>
    /// Gets a value indicating whether the document has a soft mask group or a pattern cell without resources, or an
    /// appearance with a layer: the renderer does not look for the layers of the first ones in the resources of the page,
    /// and paints the last one, where the optimizer follows the other readers.
    /// </summary>
    private static bool HasContentOfUnknownResources(PdfDocument document)
    {
        foreach (var reference in document.Objects.GetReferences())
        {
            if (reference.Resolve() is PdfStream { Dictionary: var dictionary } && ((!dictionary.ContainsKey(PdfNames.Resources) && (dictionary.ContainsKey(PdfNames.Group) || dictionary.ContainsKey(PdfName.Create("PatternType")))) || dictionary.ContainsKey(PdfName.Create("OC"))))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Indicates whether a page, or another node of the page tree, is also in the name tree of the destinations or in the
    /// fields of the form: these trees have the same <c>/Kids</c> entry, so the removal of a page changes the other tree, and
    /// the result depends on the order of the removals.
    /// </summary>
    private static bool SharesPageTreeNodes(PdfDocument document)
    {
        // The parents that the pages give can be wrong: the nodes are found from the root
        var pageNodes = GetNodes(document.Pages.Select(page => page.Dictionary).Append(document.Catalog.Get<PdfDictionary>(PdfNames.Pages)));
        var fields = document.Catalog.Get<PdfDictionary>(PdfNames.AcroForm)?.Get<PdfArray>(PdfName.Create("Fields"));
        return GetNodes(GetDictionaries(fields).Append(document.Catalog.Get<PdfDictionary>(PdfNames.Names)?.Get<PdfDictionary>(PdfNames.Dests))).Overlaps(pageNodes);

        static HashSet<PdfDictionary> GetNodes(IEnumerable<PdfDictionary?> roots)
        {
            var result = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
            var nodes = new Stack<PdfDictionary?>(roots);
            while (nodes.TryPop(out var node))
            {
                if (node is null || !result.Add(node))
                    continue;

                foreach (var kid in GetDictionaries(node.Get<PdfArray>(PdfNames.Kids)))
                {
                    nodes.Push(kid);
                }
            }

            return result;
        }

        static IEnumerable<PdfDictionary> GetDictionaries(PdfArray? array)
        {
            for (var i = 0; i < array?.Count; i++)
            {
                if (array.GetResolved(i) is PdfDictionary dictionary)
                    yield return dictionary;
            }
        }
    }

    /// <summary>
    /// The input is a byte whose bits choose the pages to remove (the first eight), then a PDF file. Removing the pages
    /// together writes the file that removing them one by one does, which has the other pages, no page that was removed,
    /// and nothing to repair.
    /// </summary>
    [FuzzTarget("pdf-remove-pages", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetRemovePagesSeeds))]
    [FuzzDictionary(nameof(RemovePagesTokens))]
    internal static void RemovePages(byte mask, ReadOnlySpan<byte> data)
    {
        // The mark of the pages to remove. It depends on the input, so that the input cannot have it
        var file = data.ToArray();
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(file));
        var removedName = PdfName.Create("FuzzRemoved" + hash);
        var annotationName = PdfName.Create("FuzzAnnotation" + hash);
        try
        {
            var together = Open();
            var pages = GetRemoved(together);
            if (pages.Count == 0)
                return;

            var count = together.Pages.Count - pages.Count;
            FuzzAssert.Equal(pages.Count, together.Pages.RemoveAll(pages.Contains), "The number of pages removed is wrong");
            FuzzAssert.Equal(count, together.Pages.Count, "The number of pages left is wrong");
            var saved = together.ToByteArray();

            var alone = Open();
            foreach (var page in GetRemoved(alone))
            {
                alone.Pages.RemoveAt(alone.Pages.IndexOf(page));
            }

            // An annotation of a removed page that something else keeps loses its destination only when the page it goes to is
            // removed before its own page
            var read = PdfDocument.Open(saved, ReadOptions);
            FuzzAssert.True(
                saved.AsSpan().SequenceEqual(alone.ToByteArray()) || SharesPageTreeNodes(Open()) || read.Objects.GetReferences().Any(reference => reference.Resolve() is PdfDictionary dictionary && dictionary.ContainsKey(annotationName)),
                "Removing the pages together does not give the file that removing them one by one gives");

            FuzzAssert.False(read.IsRepaired, "The document is repaired when it is read");
            FuzzAssert.Equal(count, read.Pages.Count, "The saved document does not have the pages left");
            foreach (var reference in read.Objects.GetReferences())
            {
                FuzzAssert.False(reference.Resolve() is PdfDictionary dictionary && dictionary.ContainsKey(removedName), "A removed page is in the saved document");
            }
        }
        catch (PdfException)
        {
        }
        catch (InvalidOperationException ex) when (IsObjectNumberExhausted(ex))
        {
            // The file uses the highest object numbers: the repaired page tree cannot add a node
        }

        PdfDocument Open()
        {
            var document = PdfDocument.Open(file, ReadOptions);
            foreach (var page in GetRemoved(document))
            {
                page.Dictionary[removedName] = PdfInteger.Get(1);
                if (page.Dictionary.Get<PdfArray>(PdfNames.Annots) is not { } annotations)
                    continue;

                for (var i = 0; i < annotations.Count; i++)
                {
                    if (annotations.GetResolved(i) is PdfDictionary annotation)
                    {
                        annotation[annotationName] = PdfInteger.Get(1);
                    }
                }
            }

            return document;
        }

        // The catalog can be a page of a malformed page tree: it is always written
        HashSet<PdfPage> GetRemoved(PdfDocument document) => [.. document.Pages.Take(8).Where((page, index) => (mask & (1 << index)) != 0 && !ReferenceEquals(page.Dictionary, document.Catalog))];
    }

    /// <summary>
    /// The input is a number of bytes to add before a PDF file whose offsets count from its header. An incremental save
    /// keeps the origin of the offsets: without these bytes, the output is a file that needs no repair.
    /// </summary>
    [FuzzTarget("pdf-incremental-offset-origin", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetOffsetOriginSeeds))]
    [FuzzDictionary(nameof(PdfTokens))]
    internal static void IncrementalOffsetOrigin(byte prefixLength, ReadOnlySpan<byte> data)
    {
        try
        {
            // A repair does not use the offsets, and a scan replaces those that are wrong
            var original = PdfDocument.Open(data.ToArray(), ReadOptions);
            original.ValidateStructure();
            if (original.IsRepaired || original.Reader is not { HeaderOffset: 0, HasScannedObjects: false, HasObjectsAffectedByAppendedBytes: false } || !data.StartsWith("%PDF-"u8))
                return;

            var prefix = new byte[prefixLength];
            prefix.AsSpan().Fill((byte)'x');
            var document = PdfDocument.Open((byte[])[.. prefix, .. data], ReadOptions);
            document.ValidateStructure();
            if (document.IsRepaired || document.Reader is not { HasScannedObjects: false } reader || reader.OffsetOrigin != prefixLength)
                return;

            var name = PdfName.Create("FuzzPrivate");
            document.Catalog[name] = document.Objects.Add(new PdfDictionary { [name] = PdfReal.Get(0.5) });
            using var output = new MemoryStream();
            document.SaveIncremental(output);

            var read = PdfDocument.Open(output.ToArray()[prefixLength..], ReadOptions);
            read.ValidateStructure();
            FuzzAssert.False(read.IsRepaired, "The update has offsets with another origin: the file is repaired");
            FuzzAssert.False(read.Reader!.HasScannedObjects, "The update has offsets with another origin: an object is looked up");
            FuzzAssert.True(read.Catalog.Get<PdfDictionary>(name)?.GetResolved(name) is PdfReal { Value: 0.5 }, "The update is not read");
        }
        catch (PdfException)
        {
        }
        catch (InvalidOperationException ex) when (IsObjectNumberExhausted(ex) || ex.Message.Contains("rebuilt", StringComparison.Ordinal))
        {
        }
    }

    /// <summary>
    /// The input is a list of 64-bit floating-point numbers. A number read from a file is written without exponent, and
    /// read as the same value; the one of an application is written with six decimals at most.
    /// </summary>
    [FuzzTarget("pdf-number-round-trip", MaxLength = 1024)]
    [FuzzSeedSource(nameof(GetRealNumberSeeds))]
    internal static void NumberRoundTrip(ReadOnlySpan<byte> data)
    {
        Span<byte> buffer = stackalloc byte[PdfNumberFormatter.MaxLength];
        for (; data.Length >= sizeof(double); data = data[sizeof(double)..])
        {
            var value = BinaryPrimitives.ReadDoubleLittleEndian(data);
            if (!double.IsFinite(value))
                continue;

            var text = buffer[..PdfNumberFormatter.FormatExact(value, buffer)];
            FuzzAssert.False(text.ContainsAnyExcept("-.0123456789"u8), "The number has a character that is not a digit, a sign or a point");
            FuzzAssert.Equal(value, double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture), "The number is not read as the same value");
            var parsed = PdfDocument.Open(CreatePdfASeed("", "<< >>", "", "/FuzzNumber " + Encoding.ASCII.GetString(text))).Catalog[PdfName.Create("FuzzNumber")];
            FuzzAssert.True(parsed is PdfNumber number && number.DoubleValue == value, "The number is not read from a file as the same value");

            var rounded = Encoding.ASCII.GetString(buffer[..PdfNumberFormatter.Format(value, buffer)]);
            var point = rounded.IndexOf('.', StringComparison.Ordinal);
            FuzzAssert.True(point < 0 || rounded.Length - point - 1 <= PdfNumberFormatter.MaxDecimals, "The number has more than six decimals");
            FuzzAssert.True(Math.Abs(value) > 1e6 || Math.Abs(double.Parse(rounded, CultureInfo.InvariantCulture) - value) < 5.1e-7, "The rounded number is another number");
        }
    }

    private static void CheckSamePixels(Image<Rgba32> before, Image<Rgba32> after, string change)
    {
        // The rounding of the colors that go through a color space
        const int Tolerance = 2;
        FuzzAssert.Equal((before.Width, before.Height), (after.Width, after.Height), $"{change} changed the size of a page");
        for (var y = 0; y < before.Height; y++)
        {
            for (var x = 0; x < before.Width; x++)
            {
                var (expected, actual) = (before.Frames[0][x, y], after.Frames[0][x, y]);
                if (Math.Abs(expected.R - actual.R) > Tolerance || Math.Abs(expected.G - actual.G) > Tolerance || Math.Abs(expected.B - actual.B) > Tolerance || Math.Abs(expected.A - actual.A) > Tolerance)
                {
                    FuzzAssert.Fail(string.Create(CultureInfo.InvariantCulture, $"{change} changed the pixel ({x}, {y}) from {expected} to {actual}"));
                }
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetOptimizerRenderingSeeds()
    {
        foreach (var seed in GetPdfSeeds())
        {
            yield return seed;
        }

        const string Layers = "/OCProperties << /OCGs [5 0 R 6 0 R] /D << /OFF [5 0 R] >> >>";
        const string Properties = "/Properties << /H 5 0 R /V 6 0 R >>";
        const string Form = "/Type /XObject /Subtype /Form /BBox [0 0 100 100] /Resources << " + Properties + " >>";
        const string Hidden = "<< /Type /OCG /Name (Hidden) >>";
        const string Visible = "<< /Type /OCG /Name (Visible) >>";
        yield return ("layers-content", CreatePdfASeed("/OC /H BDC 1 0 0 rg 0 0 50 100 re f EMC /OC /V BDC 0 0 1 rg 50 0 50 100 re f EMC", "<< " + Properties + " >>", "", Layers, Hidden, Visible));
        yield return ("layers-soft-mask", CreatePdfASeed(
            "0 1 0 rg 0 0 100 100 re f /GS gs 1 0 0 rg 0 0 100 100 re f",
            "<< /ExtGState << /GS << /SMask << /S /Luminosity /G 7 0 R >> >> >> >>",
            "",
            Layers,
            Hidden,
            Visible,
            PdfASeedStream("/OC /H BDC 1 g 0 0 100 100 re f EMC 1 g 0 0 20 20 re f", Form + " /Group << /S /Transparency /CS /DeviceGray >>")));
        yield return ("layers-type3-font", CreatePdfASeed(
            "BT /T 80 Tf 0 0 Td (a) Tj ET",
            "<< /Font << /T 7 0 R >> >>",
            "",
            Layers,
            Hidden,
            Visible,
            "<< /Type /Font /Subtype /Type3 /FontBBox [0 0 1 1] /FontMatrix [1 0 0 1 0 0] /FirstChar 97 /LastChar 97 /Widths [1] /Encoding << /Type /Encoding /Differences [97 /a] >> /Resources << " + Properties + " >> /CharProcs << /a 8 0 R >> >>",
            PdfASeedStream("1 0 d0 /OC /H BDC 1 0 0 rg 0 0 1 1 re f EMC 0 0 1 rg 0 0 0.5 0.5 re f", "")));
        yield return ("layers-form", CreatePdfASeed(
            "/A Do /B Do",
            "<< /XObject << /A 7 0 R /B 8 0 R >> >>",
            "/Annots [9 0 R]",
            Layers,
            Hidden,
            Visible,
            PdfASeedStream("1 0 0 rg 0 0 50 50 re f", Form + " /OC 5 0 R"),
            PdfASeedStream("0 0 1 rg 50 50 50 50 re f", Form + " /OC 6 0 R"),
            "<< /Type /Annot /Subtype /Stamp /Rect [0 50 50 100] /F 4 /OC 5 0 R /AP << /N 8 0 R >> >>"));
        yield return ("layers-membership", CreatePdfASeed("/OC /M BDC 1 0 0 rg 0 0 50 100 re f EMC /OC /N BDC 0 0 1 rg 50 0 50 100 re f EMC", "<< /Properties << /M << /Type /OCMD /OCGs [6 0 R] /VE [/Not 6 0 R] >> /N << /Type /OCMD /OCGs [5 0 R] /P /AllOff >> >> >>", "", Layers, Hidden, Visible));
        yield return ("nested-forms", CreatePdfASeed(
            "/A Do",
            "<< /XObject << /A 5 0 R /B 6 0 R /C 7 0 R /Unused 7 0 R >> >>",
            "",
            "",
            PdfASeedStream("/B Do /B Do /B Do", "/Type /XObject /Subtype /Form /BBox [0 0 100 100]"),
            PdfASeedStream("/C Do /C Do /C Do", "/Type /XObject /Subtype /Form /BBox [0 0 100 100]"),
            PdfASeedStream("1 0 0 rg 0 0 50 50 re f", "/Type /XObject /Subtype /Form /BBox [0 0 100 100]")));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetRemovePagesSeeds()
    {
        foreach (var (name, data) in GetPdfSeeds())
        {
            yield return (name, [1, .. data]);
        }

        var file = CreateReferencedPages();
        yield return ("references-first", [1, .. file]);
        yield return ("references-second", [2, .. file]);
        yield return ("references-both", [3, .. file]);
        yield return ("references-all", [7, .. file]);
    }

    /// <summary>Creates three pages that threads, actions, bookmarks, named destinations, the structure and a form refer to.</summary>
    private static byte[] CreateReferencedPages()
    {
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R /Threads [6 0 R] /OpenAction << /S /URI /URI (u) /Next << /S /GoTo /D [4 0 R /Fit] >> >> /Dests << /a [3 0 R /Fit] /b << /D [4 0 R /Fit] >> >> /Outlines 10 0 R /StructTreeRoot 12 0 R /AcroForm << /Fields [15 0 R] >> /Private [4 0 R 17 0 R] >>",
            "<< /Type /Pages /Kids [3 0 R 4 0 R 5 0 R] /Count 3 /MediaBox [0 0 100 100] >>",
            "<< /Type /Page /Parent 2 0 R /B [7 0 R] /StructParents 0 /Annots [15 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /B [8 0 R] /StructParents 1 /AA << /O << /S /GoTo /D [3 0 R /Fit] >> >> >>",
            "<< /Type /Page /Parent 2 0 R /B [9 0 R] /Annots [<< /Type /Annot /Subtype /Link /Rect [0 0 9 9] /A << /S /URI /URI (u) /Next << /S /GoTo /D [3 0 R /Fit] >> >> >>] >>",
            "<< /Type /Thread /F 7 0 R >>",
            "<< /Type /Bead /T 6 0 R /P 3 0 R /R [0 0 9 9] /N 8 0 R /V 9 0 R >>",
            "<< /Type /Bead /P 4 0 R /R [0 0 9 9] /N 9 0 R /V 7 0 R >>",
            "<< /Type /Bead /P 5 0 R /R [0 0 9 9] /N 7 0 R /V 8 0 R >>",
            "<< /Type /Outlines /First 11 0 R /Last 11 0 R >>",
            "<< /Title (B) /Parent 10 0 R /Dest [4 0 R /Fit] /First 11 0 R >>",
            "<< /Type /StructTreeRoot /K 13 0 R /ParentTree << /Nums [0 [13 0 R] 1 [14 0 R]] >> >>",
            "<< /Type /StructElem /S /P /P 12 0 R /Pg 3 0 R /K [0 14 0 R << /Type /OBJR /Pg 3 0 R /Obj 15 0 R >>] >>",
            "<< /Type /StructElem /S /P /P 13 0 R /Pg 4 0 R /K << /Type /MCR /MCID 0 /Pg 4 0 R >> >>",
            "<< /T (F) /FT /Tx /Kids [16 0 R] >>",
            "<< /Type /Annot /Subtype /Widget /Parent 15 0 R /Rect [0 0 9 9] /P 3 0 R >>",
            "3 0 R",
        ];
        var builder = new StringBuilder("%PDF-1.7\n");
        for (var i = 0; i < objects.Length; i++)
        {
            builder.Append(CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }

        return Encoding.Latin1.GetBytes(builder.Append("trailer\n<< /Root 1 0 R >>\n%%EOF\n").ToString());
    }

    private static IEnumerable<(string Name, byte[] Data)> GetOffsetOriginSeeds()
    {
        // The offsets of these files are right
        foreach (var useObjectStreams in new[] { false, true })
        {
            var document = new PdfDocument();
            document.Pages.Add(PdfSize.A5).CreateContentBuilder().AppendRawContent("0 0 10 10 re f"u8);
            var suffix = useObjectStreams ? "-streams" : "-table";
            var file = document.ToByteArray(new PdfSaveOptions { UseObjectStreams = useObjectStreams });
            yield return ("none" + suffix, [0, .. file]);
            yield return ("prefix" + suffix, [9, .. file]);
            yield return ("long-prefix" + suffix, [255, .. file]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetRealNumberSeeds()
    {
        double[] values = [0, -0.0, 0.5, 0.1, 4e-7, -4e-7, 1d / 2048, 595.276, 1e20, 123456.12345678, double.Epsilon, double.MaxValue, double.MinValue, 2.2250738585072014E-308, 1e-6, 0.0000005, 9007199254740993, 1d / (1 << 25), 4.1045368012983762E-289];
        var data = new byte[values.Length * sizeof(double)];
        for (var i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteDoubleLittleEndian(data.AsSpan(i * sizeof(double)), values[i]);
        }

        yield return ("values", data);
        yield return ("one", data[(4 * sizeof(double))..(5 * sizeof(double))]);
    }
}
