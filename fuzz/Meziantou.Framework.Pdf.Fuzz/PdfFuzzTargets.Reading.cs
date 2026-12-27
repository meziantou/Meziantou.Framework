using System.Buffers.Binary;
using System.IO.Compression;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Pdf.Filters;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Parsing;
using Meziantou.Framework.Pdf.Rendering;
using Meziantou.Framework.Pdf.Signing;
using Meziantou.Framework.Pdf.Text;

namespace Meziantou.Framework.Pdf.Fuzz;

/// <summary>
/// Reading a document in full, the filters, the parser of the objects and of the numbers, and the text of right-to-left
/// content streams.
/// </summary>
public static partial class PdfFuzzTargets
{
    private const int MaxReadPages = 10;
    private const int MaxStructureElements = 1000;

    // The fixtures that are encrypted with a user password use this one
    private const string FixturePassword = "user";

    // The prefix of the resources that are the seeds of pdf-document only: the damaged and encrypted fixtures
    private const string DocumentSeedsPrefix = "document-seeds/";

    private const int BitmapWidth = 61;
    private const int BitmapHeight = 23;

    private static readonly PdfName RowsName = PdfName.Create("Rows");
    private static readonly PdfName EncodedByteAlignName = PdfName.Create("EncodedByteAlign");
    private static readonly PdfName EndOfBlockName = PdfName.Create("EndOfBlock");
    private static readonly PdfName Jbig2GlobalsName = PdfName.Create("JBIG2Globals");
    private static readonly PdfName BrotliDictionaryName = PdfName.Create("D");

    private static readonly string[] FilterNames = ["FlateDecode", "LZWDecode", "ASCIIHexDecode", "ASCII85Decode", "RunLengthDecode", "DCTDecode", "JPXDecode", "CCITTFaxDecode", "JBIG2Decode", "BrotliDecode"];

    private static readonly int[] CcittKValues = [-1, 0, 1, 2, 4, -5, int.MaxValue];
    private static readonly int[] CcittColumnValues = [0, -1, 1, 7, 8, BitmapWidth - 1, BitmapWidth + 1, 1728, 65536, int.MaxValue];
    private static readonly int[] CcittRowValues = [0, -1, 1, BitmapHeight - 1, BitmapHeight + 1, 100_000, int.MaxValue];
    private static readonly int[] PredictorBitsPerComponent = [1, 2, 4, 8, 16, 3];

    /// <summary>A low resolution and a bounded amount of work: the cost of a page stays small whatever its content.</summary>
    private static readonly PdfRenderOptions ReadingRenderOptions = new()
    {
        Dpi = 12,
        MaxOperations = 2_000_000,
        UseSystemFonts = false,
    };

    /// <summary>The same options, the glyphs copied from cached masks.</summary>
    private static readonly PdfRenderOptions CachedGlyphRenderOptions = new()
    {
        Dpi = 12,
        MaxOperations = 2_000_000,
        UseSystemFonts = false,
        GlyphRendering = PdfGlyphRendering.Cached,
    };

    private static readonly string[] DocumentTokens =
    [
        "<<", ">>", "[", "]", "(", ")", "<", ">", "/", "%", " R", " obj", "endobj", "stream\n", "\nendstream", "xref", "trailer", "startxref", "null", "true",
        "/Length", "/Filter", "/FlateDecode", "/LZWDecode", "/ASCII85Decode", "/ASCIIHexDecode", "/RunLengthDecode", "/DCTDecode", "/BrotliDecode", "/DecodeParms", "/Predictor 12", "/Columns 4",
        "/Type", "/Pages", "/Kids", "/Count", "/Parent", "/Contents", "/Resources", "/Font", "/XObject", "/Prev", "/XRefStm", "/ObjStm", "/W [1 2 1]", "/Index",
        "/Encrypt", "/V", "/R", "/O", "/U", "/P", "/CF", "/StmF", "/StrF", "/Annots", "/Outlines", "/StructTreeRoot", "/EmbeddedFiles", "/Metadata", "/AcroForm", "/Sig",
        "BT", "ET", "Tf", "Tj", "TJ", "Td", "Tm", "Do", "q", "Q", "cm", "BI", "ID", "EI", "-1", "0", "4294967296", "99999999999", "1e9", "-.5", "#", "\\", "\0",
    ];

    private static readonly string[] NumberTokens = [".", "-", "+", "0", "9", "e", "E", "00000000000000000000", "99999999999999999999"];

    private static readonly byte[][] FilterTokens = FuzzDictionary.Binary([
        "x\u009C", "x\u0001", "xÚ", "\u0080", "\u0081", "~>", "<~", ">", "z", "ÿØ", "ÿÙ", "ÿO", "ÿQ", "jP  ", "\0\0\0\0", "\u0001", "ÿ",
        "\0\u0001", "\0\0\0\u0001", "0", "&", "1", "2", "3", "0\u0001", "&\u0001", "1\u0001",
    ]);

    /// <summary>
    /// The first byte holds options: bit 0 opens the document with the password of the encrypted fixtures, and bit 1 skips
    /// the rendering of the first page. The rest is a PDF file. Reading it (pages, content, text, annotations, outline,
    /// metadata, embedded files, structure tree, print production report, signatures), rendering it and writing it in full
    /// only throws <see cref="PdfException"/>; reading it from a stream, synchronously or not, gives the same pages and
    /// texts; a document that is written can be read back, without repair, with the same pages; and so can the document
    /// after a redaction, watermarks, an optimization and a conversion to PDF/A, and the output of the sanitizer.
    /// </summary>
    [FuzzTarget("pdf-document", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetDocumentSeeds))]
    [FuzzDictionary(nameof(DocumentTokens))]
    internal static void Document(byte options, ReadOnlySpan<byte> data)
    {
        var bytes = data.ToArray();
        var readOptions = new PdfReadOptions
        {
            MaxDecodedStreamLength = 4 * 1024 * 1024,
            MaxNestingDepth = 64,
            Password = (options & 1) != 0 ? FixturePassword : null,
        };

        try
        {
            ReadDocument(bytes, readOptions, render: (options & 2) == 0);
        }
        catch (PdfException)
        {
        }

        try
        {
            PdfSignatureVerifier.Verify(bytes, readOptions);
        }
        catch (PdfException)
        {
        }
    }

    private static void ReadDocument(byte[] data, PdfReadOptions options, bool render)
    {
        var document = PdfDocument.Open(data, options);
        FuzzAssert.True(!document.IsRepaired || document.Diagnostics.Any(diagnostic => diagnostic.Kind == PdfDiagnosticKind.CrossReferenceRebuilt), "A repaired document does not report that its cross-reference information was rebuilt");

        var pageCount = document.Pages.Count;
        var texts = new List<string>();
        foreach (var page in document.Pages.Take(MaxReadPages))
        {
            _ = page.MediaBox;
            _ = page.Rotation;
            try
            {
                _ = page.GetContentData();
            }
            catch (PdfException)
            {
                // A damaged content stream: the page is still read
            }

            texts.Add(page.ExtractText());
            foreach (var annotation in page.Annotations)
            {
                _ = annotation.Rectangle;
                _ = annotation.Border.Width;
                switch (annotation)
                {
                    case PdfLinkAnnotation link:
                        _ = link.Uri;
                        _ = link.Destination;
                        break;
                    case PdfMarkupAnnotation markup:
                        _ = markup.Popup;
                        _ = markup.InReplyTo;
                        break;
                    case PdfWidgetAnnotation widget:
                        _ = widget.AppearanceCharacteristics.Rotation;
                        break;
                }
            }
        }

        if (render && pageCount > 0)
        {
            Tolerate(() =>
            {
                using var image = PdfRenderer.RenderPage(document.Pages[0], ReadingRenderOptions);
            });
            Tolerate(() =>
            {
                using var image = PdfRenderer.RenderPage(document.Pages[0], CachedGlyphRenderOptions);
            });
        }

        _ = document.Information.Title;
        _ = document.Information.ModificationDate;
        foreach (var item in document.Outlines)
        {
            _ = item.Title;
            _ = item.Destination;
        }

        Tolerate(() => document.GetXmpMetadata());
        Tolerate(() =>
        {
            foreach (var file in document.EmbeddedFiles.Take(16))
            {
                _ = file.FileName;
                Tolerate(() => file.GetData());
            }
        });
        Tolerate(() => ReadStructureTree(document.StructureTree));
        Tolerate(() => FuzzAssert.Equal(pageCount, PdfPrintProductionReport.Create(document).Pages.Count, "The print production report does not have every page"));

        using (var stream = new MemoryStream(data, writable: false))
        {
            CheckSameDocument(PdfDocument.Open(stream, options), pageCount, texts, "Open(Stream)");
        }

        using (var stream = new MemoryStream(data, writable: false))
        {
            CheckSameDocument(PdfDocument.OpenAsync(stream, options).GetAwaiter().GetResult(), pageCount, texts, "OpenAsync(Stream)");
        }

        CheckReadBack(document.ToByteArray(), options, pageCount, "default options");
        CheckReadBack(document.ToByteArray(new PdfSaveOptions { CompressStreams = false, UseObjectStreams = false }), options, pageCount, "uncompressed streams, no object streams");
        CheckDocumentRoundTrip(PdfDocument.Open(data, options), options);
        CheckDocumentComparison(document, options);
        CheckDocumentOptimizer(PdfDocument.Open(data, options), options, pageCount);
        CheckDocumentSanitizer(data, options, pageCount);
        if (pageCount > 0)
        {
            CheckDocumentRedaction(PdfDocument.Open(data, options), options, pageCount);
            CheckDocumentWatermark(PdfDocument.Open(data, options), options, pageCount);

            // One level of each version of PDF the parts are based on, chosen by the input so that each input converts once
            var level = (data.Length % 3) switch
            {
                0 => PdfAConformance.PdfA3B,
                1 => PdfAConformance.PdfA1B,
                _ => PdfAConformance.PdfA4,
            };
            CheckDocumentPdfAConversion(PdfDocument.Open(data, options), level, options, pageCount);
        }
    }

    /// <summary>Runs an independent part of the checks: a documented exception there does not stop the others.</summary>
    private static void Tolerate(Action action)
    {
        try
        {
            action();
        }
        catch (PdfException)
        {
        }
    }

    private static bool IsObjectNumberExhausted(InvalidOperationException exception) => exception.Message.StartsWith("No object number", StringComparison.Ordinal);

    /// <summary>
    /// The writer is deterministic and keeps the document (<see cref="PdfRoundTripValidator"/>): the document is written,
    /// read back and written again, and the two outputs have the same pages, objects and bytes.
    /// </summary>
    private static void CheckDocumentRoundTrip(PdfDocument document, PdfReadOptions options)
    {
        PdfRoundTripResult result;
        try
        {
            result = PdfRoundTripValidator.Validate(document, readOptions: options);
        }
        catch (PdfException)
        {
            return;
        }
        catch (InvalidOperationException ex) when (IsObjectNumberExhausted(ex))
        {
            return;
        }

        FuzzAssert.True(result.Succeeded, $"The round trip of the document failed: {result.Failure}");
    }

    /// <summary>The document written and read back shows the same elements as the document (<see cref="PdfDocumentComparer"/>).</summary>
    private static void CheckDocumentComparison(PdfDocument document, PdfReadOptions options)
    {
        if (document.Pages.Count > MaxReadPages)
            return;

        byte[] written;
        try
        {
            written = document.ToByteArray();
        }
        catch (InvalidOperationException ex) when (IsObjectNumberExhausted(ex))
        {
            return;
        }

        Tolerate(() =>
        {
            var comparison = PdfDocumentComparer.Compare(document, PdfDocument.Open(written, options));
            FuzzAssert.True(comparison.AreEquivalent, $"The document written does not show the same elements: {comparison}");
        });
    }

    /// <summary>
    /// Plans every change of the optimizer: the plan is valid JSON, applying it keeps the pages, and the document is
    /// written and read back.
    /// </summary>
    private static void CheckDocumentOptimizer(PdfDocument document, PdfReadOptions options, int pageCount)
    {
        try
        {
            var plan = PdfOptimizer.CreatePlan(document, new PdfOptimizationOptions
            {
                RemoveMetadata = true,
                RemoveJavaScript = true,
                RemoveAttachments = true,
                RemovePageThumbnails = true,
                RemoveComments = true,
                RemoveOpenAction = true,
                RemoveXfa = true,
                RemoveFormFields = true,
                RemoveBookmarks = true,
                FlattenOptionalContent = true,
                PruneUnusedResources = true,
                PruneUnreachableObjects = true,
                CompressStreams = true,
                MaxImageResolution = 36,
                AllowSignatureInvalidation = true,
            });
            using (System.Text.Json.JsonDocument.Parse(plan.ToJson()))
            {
            }

            PdfOptimizer.Apply(plan);
            FuzzAssert.Equal(pageCount, document.Pages.Count, "The optimizer changed the number of pages");
            CheckReadBack(document.ToByteArray(), options, pageCount, "after an optimization");
        }
        catch (PdfException)
        {
        }
        catch (InvalidOperationException ex) when (IsObjectNumberExhausted(ex))
        {
        }
    }

    /// <summary>The sanitizer keeps the bytes of the file, keeps the pages, and has nothing left to repair in its output.</summary>
    private static void CheckDocumentSanitizer(byte[] data, PdfReadOptions options, int pageCount)
    {
        PdfSanitizationResult result;
        try
        {
            result = PdfSaveSanitizer.Sanitize(data, options);
        }
        catch (PdfException)
        {
            return;
        }
        catch (InvalidOperationException ex) when (IsObjectNumberExhausted(ex) || ex.Message.Contains("rebuilt", StringComparison.Ordinal))
        {
            // A damaged file cannot be updated incrementally
            return;
        }

        if (!result.HasChanges)
        {
            FuzzAssert.True(result.Output.Span.SequenceEqual(data), "The sanitizer changed a file it did not repair");
            return;
        }

        FuzzAssert.True(result.Output.Span.StartsWith(data), "The sanitizer did not keep the bytes of the file");
        var again = PdfSaveSanitizer.Sanitize(result.Output, options);
        FuzzAssert.False(again.HasChanges, $"The output of the sanitizer still needs repairs: {string.Join(", ", again.Repairs)}");
        FuzzAssert.Equal(pageCount, PdfDocument.Open(result.Output, options).Pages.Count, "The sanitizer changed the number of pages");
    }

    /// <summary>
    /// Redacts the left half of the first page: no glyph is left inside it, and the document is written and read back. A
    /// glyph whose box is inside the area touches it, so the redaction removed it; the boxes of the replacement texts are
    /// the union of the boxes of their glyphs, which is inside the area only when all of them are.
    /// </summary>
    private static void CheckDocumentRedaction(PdfDocument document, PdfReadOptions options, int pageCount)
    {
        var page = document.Pages[0];
        var box = page.MediaBox;
        var area = new PdfRectangle(box.Left, box.Bottom, box.Left + (box.Width / 2), box.Top);
        try
        {
            page.Redact([area], new PdfRedactionOptions { FillColor = null });
        }
        catch (PdfException)
        {
            return;
        }
        catch (InvalidOperationException)
        {
            // The file uses the highest object numbers, and no object can be added
            return;
        }

        Tolerate(() =>
        {
            foreach (var glyph in page.ExtractTextLayout().Lines.SelectMany(line => line.Glyphs))
            {
                var bounds = glyph.Bounds;
                FuzzAssert.False(bounds.Width > 0 && bounds.Height > 0 && bounds.Left > area.Left && bounds.Right < area.Right && bounds.Bottom > area.Bottom && bounds.Top < area.Top, $"The glyph '{glyph.Text}' at {bounds} is left in the redacted area {area}");
            }
        });

        CheckReadBack(document.ToByteArray(), options, pageCount, "after a redaction");
    }

    /// <summary>
    /// Adds watermarks, from the boxes and the rotation of the file: under the first page, over every page, tiled over
    /// every page, and in the corner of the pages after the first one. The document is written and read back.
    /// </summary>
    private static void CheckDocumentWatermark(PdfDocument document, PdfReadOptions options, int pageCount)
    {
        try
        {
            document.Pages[0].AddWatermark("DRAFT", new PdfWatermarkOptions { Placement = PdfContentPlacement.Under });
            document.AddWatermark("CONFIDENTIAL");
            document.AddWatermark("COPY", new PdfWatermarkOptions { IsTiled = true, Placement = PdfContentPlacement.Under });
            document.AddWatermark("TOP SECRET", new PdfWatermarkOptions { Position = PdfWatermarkPosition.BottomRight, Margin = 10, FirstPageIndex = 1 });
        }
        catch (InvalidOperationException)
        {
            // The file uses the highest object numbers: no object can be added
            return;
        }

        CheckReadBack(document.ToByteArray(), options, pageCount, "after a watermark");
    }

    /// <summary>Converts the document to a level of PDF/A: when the conversion succeeds, the save, which checks the same requirements, writes it, and it is read back.</summary>
    private static void CheckDocumentPdfAConversion(PdfDocument document, PdfAConformance level, PdfReadOptions options, int pageCount)
    {
        PdfAConversionResult result;
        try
        {
            result = document.ConvertToPdfA(level);
        }
        catch (PdfException)
        {
            return;
        }
        catch (InvalidOperationException)
        {
            // The file uses the highest object numbers, and no object can be added
            return;
        }

        if (!result.Succeeded)
            return;

        byte[] written;
        try
        {
            written = document.ToByteArray();
        }
        catch (InvalidOperationException ex) when (IsObjectNumberExhausted(ex))
        {
            return;
        }

        CheckReadBack(written, options, pageCount, "after a conversion to PDF/A");
    }

    private static void ReadStructureTree(PdfStructureTree tree)
    {
        _ = tree.RoleMap;
        var pending = new Stack<(PdfStructureElement Element, int Depth)>(tree.Elements.Select(element => (element, 0)));
        for (var count = 0; count < MaxStructureElements && pending.TryPop(out var item); count++)
        {
            _ = item.Element.Type;
            _ = item.Element.AlternateDescription;
            _ = item.Element.ActualText;
            _ = item.Element.Language;
            _ = item.Element.Title;
            if (item.Depth < 64)
            {
                foreach (var child in item.Element.Children)
                {
                    pending.Push((child, item.Depth + 1));
                }
            }
        }
    }

    private static void CheckSameDocument(PdfDocument document, int pageCount, List<string> texts, string method)
    {
        FuzzAssert.True(document.Pages.Count == pageCount, $"{method} reads {document.Pages.Count} pages instead of {pageCount}");
        var index = 0;
        foreach (var page in document.Pages.Take(MaxReadPages))
        {
            FuzzAssert.True(string.Equals(page.ExtractText(), texts[index], StringComparison.Ordinal), $"{method} extracts another text from the page {index}");
            index++;
        }
    }

    private static void CheckReadBack(byte[] written, PdfReadOptions options, int pageCount, string saveOptions)
    {
        PdfDocument saved;
        try
        {
            // The document is written with its encryption: it opens with the password that opened it
            saved = PdfDocument.Open(written, options);
        }
        catch (PdfException ex)
        {
            FuzzAssert.Fail($"A document written by the library ({saveOptions}) cannot be read back: {ex.Message}");
            return;
        }

        FuzzAssert.False(saved.IsRepaired, $"A document written by the library ({saveOptions}) is repaired when it is read back");
        FuzzAssert.True(saved.Pages.Count == pageCount, $"The written document ({saveOptions}) has {saved.Pages.Count} pages instead of {pageCount}");
    }

    /// <summary>
    /// The PDF files of the project and the fixtures of the unit tests (valid, damaged and encrypted), with the options
    /// that render them; the encrypted fixtures are read with and without the password.
    /// </summary>
    private static IEnumerable<(string Name, byte[] Data)> GetDocumentSeeds()
    {
        foreach (var (name, data) in GetPdfSeeds())
        {
            yield return (name, [0, .. data]);
        }

        var assembly = typeof(PdfFuzzTargets).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().Where(name => name.StartsWith(DocumentSeedsPrefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var stream = FuzzResources.Open(assembly, name);
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            var data = memory.ToArray();
            yield return (name, [0, .. data]);
            if (name.Contains("/encryption/", StringComparison.Ordinal))
                yield return (name + "-password", [1, .. data]);
        }

        foreach (var (name, data) in GetSharedObjectSeeds())
        {
            yield return (name, [0, .. data]);
        }
    }

    /// <summary>Files whose objects refer to the same arrays, strings and streams.</summary>
    private static IEnumerable<(string Name, byte[] Data)> GetSharedObjectSeeds()
    {
        const string Pages = "<< /Type /Pages /Kids [3 0 R] /Count 1 >>";
        const string Page = "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] >>";
        yield return ("shared-page-kids", Create("<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [<< /Kids 4 0 R >> << /Kids 4 0 R >> << /Kids 4 0 R >>] >>", Page, "[3 0 R 3 0 R]"));
        yield return ("shared-name-tree", Create("<< /Type /Catalog /Pages 2 0 R /Names << /EmbeddedFiles 4 0 R /JavaScript 4 0 R >> /PageLabels 4 0 R >>", Pages, Page, "<< /Kids [<< /Names 5 0 R /Nums 6 0 R >> << /Names 5 0 R /Nums 6 0 R >> << /Kids 7 0 R >> << /Kids 7 0 R >>] >>", "[(a) << /F (a) /S /JavaScript /JS 8 0 R /EF << /F 8 0 R >> >>]", "[0 << /S /D >>]", "[<< /Names 5 0 R /Nums 6 0 R >>]", Stream("", "app.alert(1)")));
        yield return ("shared-field-kids", Create("<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R 5 0 R] >> >>", Pages, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Annots 6 0 R >>", "<< /T (a) /FT /Ch /Kids 6 0 R /Opt 8 0 R /V (b) >>", "<< /T (b) /FT /Ch /Kids 6 0 R /Opt 8 0 R >>", "[7 0 R]", "<< /Type /Annot /Subtype /Widget /Rect [0 0 50 50] >>", "[(a) [(b) (c)]]"));
        yield return ("shared-structure-kids", Create("<< /Type /Catalog /Pages 2 0 R /MarkInfo << /Marked true >> /StructTreeRoot 4 0 R >>", Pages, Page, "<< /Type /StructTreeRoot /K 5 0 R >>", "[<< /S /P /K 6 0 R >> << /S /P /K 6 0 R >>]", "[<< /S /Span /K 0 >>]"));
        yield return ("shared-fonts", Create("<< /Type /Catalog /Pages 2 0 R >>", Pages, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Contents 4 0 R /Resources << /Font << /A 5 0 R /B 6 0 R >> /ColorSpace << /C [/Indexed /DeviceRGB 1 9 0 R] /D [/Indexed /DeviceRGB 1 9 0 R] >> >> >>",
            Stream("", "/C cs 1 sc BT /A 9 Tf 9 9 Td <00610062> Tj /D cs 1 sc /B 9 Tf <00610062> Tj ET"), "<< /Type /Font /Subtype /Type0 /BaseFont /A /Encoding 7 0 R /ToUnicode 7 0 R /DescendantFonts [<< /Type /Font /Subtype /CIDFontType2 /W 8 0 R >>] >>", "<< /Type /Font /Subtype /Type0 /BaseFont /B /Encoding 7 0 R /ToUnicode 7 0 R /DescendantFonts [<< /Type /Font /Subtype /CIDFontType2 /W 8 0 R /W2 8 0 R >>] >>",
            Stream("", "1 begincodespacerange <0000> <FFFF> endcodespacerange 1 begincidrange <0000> <FFFF> 0 endcidrange 1 beginbfrange <0061> <0062> <0041> endbfrange"), "[97 [500 600] 98 99 700]", Stream("", "abcdef")));
        yield return ("many-filters", Create("<< /Type /Catalog /Pages 2 0 R >>", Pages, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Contents 4 0 R >>", Stream("/Filter [" + string.Concat(Enumerable.Repeat("/AHx ", 33)) + "]", "00>")));

        static string Stream(string entries, string data) => $"<< {entries} /Length {data.Length.ToString(CultureInfo.InvariantCulture)} >>\nstream\n{data}\nendstream";

        static byte[] Create(params string[] objects)
        {
            var file = new StringBuilder("%PDF-2.0\n");
            var table = new StringBuilder();
            for (var i = 0; i < objects.Length; i++)
            {
                table.Append(CultureInfo.InvariantCulture, $"{file.Length:D10} 00000 n \n");
                file.Append(CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
            }

            var start = file.Length;
            file.Append(CultureInfo.InvariantCulture, $"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n{table}trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{start}\n%%EOF\n");
            return Encoding.ASCII.GetBytes(file.ToString());
        }
    }

    /// <summary>
    /// The first byte selects the filter, and the four next ones its parameters; the rest is the encoded data. Decoding it
    /// only throws <see cref="PdfException"/>, within the limit of the decoded length. The parameters are the predictors
    /// of the general filters, the coding, the size and the alignment of the CCITT filter, or the global segments of the
    /// JBIG2 filter or the dictionary of the Brotli filter (the first bytes of the data, as many as the parameter says).
    /// </summary>
    [FuzzTarget("pdf-filters", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetFilterSeeds))]
    [FuzzDictionary(nameof(FilterTokens))]
    internal static void FilterDecoding(byte filter, byte parameterSet, byte first, byte second, byte third, ReadOnlySpan<byte> data)
    {
        var name = FuzzReader.Pick(FilterNames, filter);
        PdfDictionary? parameters;
        byte[] brotliDictionary = [];
        switch (name)
        {
            case "CCITTFaxDecode":
                parameters = CreateCcittParameters(parameterSet, first, second, third);
                break;

            case "JBIG2Decode":
                switch (parameterSet % 3)
                {
                    case 0:
                        parameters = null;
                        break;
                    case 1:
                        parameters = new PdfDictionary { [Jbig2GlobalsName] = PdfInteger.Get(1) };
                        break;
                    default:
                        var length = Math.Min(first, data.Length);
                        var globals = new PdfStream();
                        globals.SetData(data[..length]);
                        parameters = new PdfDictionary { [Jbig2GlobalsName] = globals };
                        data = data[length..];
                        break;
                }

                break;

            case "BrotliDecode" when parameterSet % 3 == 2:
                var dictionaryLength = Math.Min(first, data.Length);
                brotliDictionary = data[..dictionaryLength].ToArray();
                var dictionaryStream = new PdfStream();
                dictionaryStream.SetData(brotliDictionary);
                parameters = new PdfDictionary { [BrotliDictionaryName] = dictionaryStream };
                data = data[dictionaryLength..];
                break;

            default:
                parameters = parameterSet % 3 != 0 ? null : new PdfDictionary
                {
                    [PdfNames.Predictor] = PdfInteger.Get((first & 1) == 0 ? 2 : 10 + (first % 6)),
                    [PdfNames.Columns] = PdfInteger.Get(second - 1),
                    [PdfNames.Colors] = PdfInteger.Get((third % 6) - 1),
                    [PdfNames.BitsPerComponent] = PdfInteger.Get(PredictorBitsPerComponent[third / 6 % PredictorBitsPerComponent.Length]),
                };
                break;
        }

        const int Limit = 1 << 20;
        byte[] decoded;
        try
        {
            decoded = DecodeFilter(data.ToArray(), name, parameters, Limit);
        }
        catch (PdfException)
        {
            return;
        }

        FuzzAssert.True(decoded.Length <= Limit, $"The filter {name} decoded {decoded.Length} bytes, beyond the limit of {Limit}");

        if (name == "BrotliDecode" && parameters is null)
        {
            // Valid data is decoded in one call as it is by blocks
            var expected = new byte[Limit];
            if (BrotliDecoder.TryDecompress(data, expected, out var length))
            {
                FuzzAssert.True(decoded.AsSpan().SequenceEqual(expected.AsSpan(0, length)), "The Brotli data is not decoded as the platform decodes it");
            }
        }

        if (brotliDictionary.Length > 0)
        {
            // The rewritten stream is valid Brotli data, which produces the dictionary, then the data
            var expected = new byte[brotliDictionary.Length + Limit];
            if (BrotliDecoder.TryDecompress(BrotliDictionaryStream.Create(data, brotliDictionary, out _), expected, out var length))
            {
                FuzzAssert.True(expected.AsSpan(0, length).StartsWith(brotliDictionary), "The rewritten Brotli data does not start with its dictionary");
                FuzzAssert.True(decoded.AsSpan().SequenceEqual(expected.AsSpan(brotliDictionary.Length, length - brotliDictionary.Length)), "The Brotli data with a dictionary is not decoded as the platform decodes the rewritten data");
            }
        }
    }

    private static byte[] EncodeBrotli(byte[] data)
    {
        var output = new byte[BrotliEncoder.GetMaxCompressedLength(data.Length)];
        FuzzAssert.True(BrotliEncoder.TryCompress(data, output, out var length), "The seed is not compressed");
        return output[..length];
    }

    private static byte[] DecodeFilter(byte[] data, string filter, PdfDictionary? parameters, long limit)
    {
        var dictionary = new PdfDictionary { [PdfNames.Filter] = PdfName.Create(filter), [PdfNames.DecodeParms] = parameters };
        return PdfFilterPipeline.Decode(data, dictionary, new PdfDecodeLimits(limit), stopBeforeImageFilters: false, out _);
    }

    /// <summary>
    /// The 2 low bits select the parameters of a seed (Modified Huffman, Group 3, Group 4); the 2 next ones keep them, remove
    /// them, or change one or two of their values, picked by the 3 other bytes.
    /// </summary>
    private static PdfDictionary? CreateCcittParameters(byte parameterSet, byte first, byte second, byte third)
    {
        var parameters = (parameterSet & 3) switch
        {
            0 => new PdfDictionary { [PdfNames.K] = PdfInteger.Get(0), [PdfNames.Columns] = PdfInteger.Get(BitmapWidth), [RowsName] = PdfInteger.Get(BitmapHeight), [EncodedByteAlignName] = PdfBoolean.True },
            1 => new PdfDictionary { [PdfNames.K] = PdfInteger.Get(0), [PdfNames.Columns] = PdfInteger.Get(BitmapWidth) },
            _ => new PdfDictionary { [PdfNames.K] = PdfInteger.Get(-1), [PdfNames.Columns] = PdfInteger.Get(BitmapWidth), [RowsName] = PdfInteger.Get(BitmapHeight), [PdfNames.BlackIs1] = PdfBoolean.True },
        };

        switch ((parameterSet >> 2) & 3)
        {
            case 0:
                return parameters;
            case 1:
                return null;
            case 2:
                SetCcittParameter(parameters, first, second);
                return parameters;
            default:
                SetCcittParameter(parameters, first, second);
                SetCcittParameter(parameters, third, (byte)(second >> 4));
                return parameters;
        }
    }

    private static void SetCcittParameter(PdfDictionary parameters, byte key, byte value)
    {
        switch (key % 6)
        {
            case 0:
                parameters[PdfNames.K] = PdfInteger.Get(FuzzReader.Pick(CcittKValues, value));
                break;
            case 1:
                parameters[PdfNames.Columns] = PdfInteger.Get(FuzzReader.Pick(CcittColumnValues, value));
                break;
            case 2:
                parameters[RowsName] = PdfInteger.Get(FuzzReader.Pick(CcittRowValues, value));
                break;
            case 3:
                parameters[PdfNames.BlackIs1] = PdfBoolean.Get((value & 1) != 0);
                break;
            case 4:
                parameters[EncodedByteAlignName] = PdfBoolean.Get((value & 1) != 0);
                break;
            default:
                parameters[EndOfBlockName] = value % 5 == 0 ? PdfInteger.Get(1) : PdfBoolean.Get((value & 1) != 0);
                break;
        }
    }

    /// <summary>
    /// Valid encoded data of each filter: a sequence of bytes encoded by the encoders of the library, a bilevel bitmap coded
    /// by the CCITT encoder of the TIFF encoder (Modified Huffman, Group 3 and Group 4), and a page of JBIG2 segments whose
    /// region is coded with MMR (in the stream, striped with a second region, or in the global segments), or whose text and
    /// halftone regions use symbol and pattern dictionaries, coded with Huffman tables or with the arithmetic coder.
    /// </summary>
    private static IEnumerable<(string Name, byte[] Data)> GetFilterSeeds()
    {
        byte[] plain = [.. Enumerable.Range(0, 2000).Select(i => (byte)(i % 13 * 7))];
        for (var i = 0; i < FilterNames.Length; i++)
        {
            var encoded = FilterNames[i] switch
            {
                "FlateDecode" => FlateFilter.Encode(plain),
                "LZWDecode" => LzwFilter.Encode(plain),
                "BrotliDecode" => EncodeBrotli(plain),
                "ASCIIHexDecode" => AsciiHexFilter.Encode(plain),
                "ASCII85Decode" => Ascii85Filter.Encode(plain),
                "RunLengthDecode" => RunLengthFilter.Encode(plain),
                "DCTDecode" or "JPXDecode" => plain,
                _ => null,
            };
            if (encoded is not null)
            {
                yield return (FilterNames[i], [(byte)i, 1, 0, 0, 0, .. encoded]);
                yield return (FilterNames[i] + "-predictor", [(byte)i, 0, 1, 5, 2 + (6 * 3), .. encoded]);
            }
        }

        // Written by the reference encoder ("brotli -q 11 -D dictionary")
        var brotli = (byte)Array.IndexOf(FilterNames, "BrotliDecode");
        var brotliDictionary = "q\nBT\n/F1 12 Tf\n72 720 Td\n(Hello) Tj\nET\nQ\n"u8.ToArray();
        yield return ("BrotliDecode-dictionary", [brotli, 2, (byte)brotliDictionary.Length, 0, 0, .. brotliDictionary, .. Convert.FromHexString("A14001C02F01D30C0031C8300A07870EED23")]);
        yield return ("BrotliDecode-unused-dictionary", [brotli, 2, (byte)brotliDictionary.Length, 0, 0, .. brotliDictionary, .. EncodeBrotli(plain)]);

        var ccitt = (byte)Array.IndexOf(FilterNames, "CCITTFaxDecode");
        yield return ("CCITTFaxDecode-modified-huffman", [ccitt, 0, 0, 0, 0, .. EncodeCcitt(TiffCompression.CcittModifiedHuffman)]);
        yield return ("CCITTFaxDecode-group-3", [ccitt, 1, 0, 0, 0, .. EncodeCcitt(TiffCompression.CcittGroup3)]);
        yield return ("CCITTFaxDecode-group-4", [ccitt, 2, 0, 0, 0, .. EncodeCcitt(TiffCompression.CcittGroup4)]);

        var jbig2 = (byte)Array.IndexOf(FilterNames, "JBIG2Decode");
        var mmr = EncodeCcitt(TiffCompression.CcittGroup4);
        byte[] region = [.. Jbig2RegionInfo(BitmapWidth, BitmapHeight, 0, 0, 0), 1, .. mmr];
        var page = Jbig2Segment(0, 48, Jbig2PageInformation(BitmapWidth, BitmapHeight, flags: 0));
        var stripedPage = Jbig2Segment(0, 48, Jbig2PageInformation(BitmapWidth, uint.MaxValue, flags: 0x40));
        yield return ("JBIG2Decode-page", [jbig2, 0, 0, 0, 0, .. page, .. Jbig2Segment(1, 38, region), .. Jbig2Segment(2, 49, [])]);
        yield return ("JBIG2Decode-striped", [jbig2, 0, 0, 0, 0, .. stripedPage, .. Jbig2Segment(1, 38, region), .. Jbig2Segment(2, 38, [.. Jbig2RegionInfo(BitmapWidth, BitmapHeight, 8, 2, 2), 1, .. mmr]), .. Jbig2Segment(3, 50, [0, 0, 0, BitmapHeight + 3]), .. Jbig2Segment(4, 49, [])]);
        yield return ("JBIG2Decode-globals", [jbig2, 2, (byte)page.Length, 0, 0, .. page, .. Jbig2Segment(1, 38, region)]);

        // A symbol of 8 x 8 pixels in a dictionary coded with the standard Huffman tables, and the text regions that place it
        // twice: the symbol itself, then a symbol of a second dictionary that aggregates it twice, or that refines it
        byte[] symbolDictionary = [0, 1, 0, 0, 0, 1, 0, 0, 0, 1, .. Bits("1110100", "1110101", "111111", "00000"), 0x3C, 0x42, 0x99, 0xA1, 0xA1, 0x99, 0x42, 0x3C, .. Bits("00000", "00001")];
        var symbols = Jbig2Segment(0, 0, symbolDictionary);
        var symbolPage = Jbig2Segment(2, 48, Jbig2PageInformation(32, 8, flags: 0));
        byte[] text = [.. Jbig2RegionInfo(32, 8, 0, 0, 0), 0, 0x11, 0, 0, 0, 0, 0, 2, .. Bits("0000", "0001", new string('0', 4 * 33), "0"), .. Bits("0", "0", "000000000", "0", "001", "0", "01")];
        byte[] aggregates = [0x10, 0x03, 0, 0, 0, 1, 0, 0, 0, 1, .. Bits("1110100", "11110000101", "00010", "0", "0", "000000000", "0", "0", "001", "0", "0", "01", "111111", "00001", "00001")];
        byte[] refinements = [0x10, 0x03, 0, 0, 0, 1, 0, 0, 0, 1, .. Bits("1110100", "1110101", "00001", "0", "0", "0", "00100"), 0x5A, 0x31, 0xC2, 0x07, .. Bits("111111", "00001", "00001")];
        yield return ("JBIG2Decode-huffman-symbols", [jbig2, 0, 0, 0, 0, .. symbolPage, .. symbols, .. Jbig2Segment(3, 6, text, 0)]);
        yield return ("JBIG2Decode-huffman-aggregates", [jbig2, 0, 0, 0, 0, .. symbolPage, .. symbols, .. Jbig2Segment(1, 0, aggregates, 0), .. Jbig2Segment(3, 6, text, 1)]);
        yield return ("JBIG2Decode-huffman-refinements", [jbig2, 0, 0, 0, 0, .. symbolPage, .. symbols, .. Jbig2Segment(1, 0, refinements, 0), .. Jbig2Segment(3, 6, text, 1)]);
        yield return ("JBIG2Decode-huffman-symbols-truncated", [jbig2, 0, 0, 0, 0, .. symbolPage, .. Jbig2Segment(0, 0, symbolDictionary[..^1])]);

        // The same text region, whose positions use the codes of a tables segment: the values 0 to 15, on 4 bits after a bit
        var tables = Jbig2Segment(4, 53, [0x24, 0, 0, 0, 0, 0, 0, 0, 16, .. Bits("001100", "000", "000")]);
        byte[] tablesText = [.. Jbig2RegionInfo(32, 8, 0, 0, 0), 0, 0x11, 0, 3, 0, 0, 0, 2, .. Bits("0000", "0001", new string('0', 4 * 33), "0"), .. Bits("0", "0", "00000", "0", "001", "0", "01")];
        yield return ("JBIG2Decode-huffman-tables", [jbig2, 0, 0, 0, 0, .. symbolPage, .. symbols, .. tables, .. Jbig2Segment(5, 6, tablesText, 0, 4)]);

        // The same symbol, then its aggregate, coded with the arithmetic coder, and the text region that places the aggregate
        yield return ("JBIG2Decode-arithmetic-symbols", [jbig2, 0, 0, 0, 0, .. Convert.FromHexString("000000000000010000001E000003FFFDFF02FEFEFE00000001000000014A7D82C2908468538899549F000000010020000100000019100203FFFDFF02FEFEFE00000001000000014A53B099F9B5B300000002300001000000130000002000000008000000000000000000000000000003062001010000001A0000002000000008000000000000000000001000000002A9687F")]);

        // The page refined with the template 1, and a halftone region of 4 x 4 cells of two patterns, coded with the arithmetic
        // coder: any data is valid
        byte[] coded = [0x5A, 0x31, 0xC2, 0x07, 0x99, 0x10, 0xFF, 0xAC];
        yield return ("JBIG2Decode-refinement", [jbig2, 0, 0, 0, 0, .. page, .. Jbig2Segment(1, 38, region), .. Jbig2Segment(2, 42, [.. Jbig2RegionInfo(BitmapWidth, BitmapHeight, 0, 0, 0), 1, .. coded])]);
        yield return ("JBIG2Decode-halftone", [jbig2, 0, 0, 0, 0, .. Jbig2Segment(0, 16, [6, 4, 4, 0, 0, 0, 1, .. coded]), .. Jbig2Segment(1, 48, Jbig2PageInformation(16, 16, flags: 0)), .. Jbig2Segment(2, 22, [.. Jbig2RegionInfo(16, 16, 0, 0, 0), 6, 0, 0, 0, 4, 0, 0, 0, 4, 0, 0, 0, 0, 0, 0, 0, 0, 4, 0, 0, 0, .. coded], 0)]);
    }

    /// <summary>
    /// The input is a tables segment of JBIG2 (T.88, B.2), the length of the segment first, then the bits to decode with the
    /// table. The values are those of a table that lists the code of each line as B.3 assigns them, and the lines that have a
    /// code are charged to the budget.
    /// </summary>
    [FuzzTarget("pdf-jbig2-huffman-table", MaxLength = 4096)]
    [FuzzSeedSource(nameof(GetJbig2HuffmanTableSeeds))]
    [FuzzDictionary(nameof(Jbig2Tokens))]
    internal static void Jbig2HuffmanTable(byte lengthByte, ReadOnlySpan<byte> data)
    {
        var length = Math.Min((int)lengthByte, data.Length);
        var segment = data[..length].ToArray();
        var bits = data[length..].ToArray();
        var budget = new Filters.Jbig2.Jbig2Budget(1 << 24);
        Filters.Jbig2.Jbig2HuffmanTable table;
        try
        {
            table = Filters.Jbig2.Jbig2HuffmanTable.Read(segment, 0, segment.Length, budget);
        }
        catch (PdfException)
        {
            return;
        }

        var codes = ReadCodes(segment);
        FuzzAssert.True(budget.Memory >= codes.Count * 16L && budget.Work >= codes.Sum(code => (long)code.Key.Length), "The lines of the table are not charged");
        var actual = new Filters.Jbig2.Jbig2BitReader(bits, 0, bits.Length);
        var expected = new Filters.Jbig2.Jbig2BitReader(bits, 0, bits.Length);
        while (!actual.IsPastEnd)
        {
            string? value;
            try
            {
                value = table.Decode(actual)?.ToString(CultureInfo.InvariantCulture) ?? "out of band";
            }
            catch (InvalidPdfContentException)
            {
                value = null;
            }

            FuzzAssert.Equal(Decode(codes, expected), value, "The value of a code is not the one of its line");
            if (value is null)
                break;
        }

        static string? Decode(Dictionary<string, (int Range, long Low, char Kind)> codes, Filters.Jbig2.Jbig2BitReader reader)
        {
            var code = "";
            while (code.Length < 32)
            {
                code += reader.ReadBit() == 1 ? '1' : '0';
                if (!codes.TryGetValue(code, out var line))
                    continue;

                if (line.Kind == 'o')
                    return "out of band";

                var offset = (long)reader.ReadBits(line.Range);
                var value = line.Kind == 'l' ? line.Low - offset : line.Low + offset;
                return value is < int.MinValue or > int.MaxValue ? null : value.ToString(CultureInfo.InvariantCulture);
            }

            return null;
        }

        static Dictionary<string, (int Range, long Low, char Kind)> ReadCodes(byte[] segment)
        {
            var prefixSize = ((segment[0] >> 1) & 7) + 1;
            var rangeSize = ((segment[0] >> 4) & 7) + 1;
            long low = BinaryPrimitives.ReadInt32BigEndian(segment.AsSpan(1));
            long high = BinaryPrimitives.ReadInt32BigEndian(segment.AsSpan(5));
            var reader = new Filters.Jbig2.Jbig2BitReader(segment, 9, segment.Length - 9);
            var lines = new List<(int Prefix, int Range, long Low, char Kind)>();
            var current = low;
            while (current < high)
            {
                var prefix = (int)reader.ReadBits(prefixSize);
                var range = (int)reader.ReadBits(rangeSize);
                lines.Add((prefix, range, current, 'n'));
                current += 1L << range;
            }

            lines.Add(((int)reader.ReadBits(prefixSize), 32, low - 1, 'l'));
            lines.Add(((int)reader.ReadBits(prefixSize), 32, high, 'u'));
            if ((segment[0] & 1) != 0)
            {
                lines.Add(((int)reader.ReadBits(prefixSize), 0, 0, 'o'));
            }

            // The codes are consecutive: the next one, with zeros up to the length of the line
            var result = new Dictionary<string, (int Range, long Low, char Kind)>(StringComparer.Ordinal);
            ulong next = 0;
            var length = 0;
            foreach (var line in lines.Where(line => line.Prefix > 0).OrderBy(line => line.Prefix))
            {
                next <<= line.Prefix - length;
                length = line.Prefix;
                result.Add(Convert.ToString((long)next, 2).PadLeft(length, '0'), (line.Range, line.Low, line.Kind));
                next++;
            }

            return result;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetJbig2HuffmanTableSeeds()
    {
        yield return Seed("standard-1", [0x42, .. BigEndian(0), .. BigEndian(65808), .. Bits("0100100", "1001000", "1110000", "00", "11")], Bits("00101", "1000000100", "1100000000000000001", "11100000000000000000000000000000010"));
        yield return Seed("out-of-band", [0x05, .. BigEndian(0), .. BigEndian(3), .. Bits("0010", "0100", "0110", "000", "000", "011")], Bits("0", "10", "110", "111", "0"));
        yield return Seed("lines-without-code", [0x04, .. BigEndian(0), .. BigEndian(4), .. Bits("0000", "0010", "0000", "0010", "000", "000")], Bits("0", "1", "0"));
        yield return Seed("too-many-codes", [0x04, .. BigEndian(0), .. BigEndian(3), .. Bits("0010", "0010", "0010", "000", "000")], Bits("0", "1"));
        yield return Seed("long-codes", [0x0A, .. BigEndian(0), .. BigEndian(2), .. Bits("1000000", "1000000", "100000", "100000")], [0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 2, 0, 0, 0, 5]);
        yield return Seed("truncated", [0x04, .. BigEndian(0), .. BigEndian(1000), 0x12], []);

        static (string Name, byte[] Data) Seed(string name, byte[] segment, byte[] bits) => (name, [(byte)segment.Length, .. segment, .. bits]);
    }

    private static byte[] Bits(params string[] codes)
    {
        var bits = string.Concat(codes);
        var data = new byte[(bits.Length + 7) / 8];
        for (var i = 0; i < bits.Length; i++)
        {
            data[i / 8] |= (byte)((bits[i] - '0') << (7 - (i % 8)));
        }

        return data;
    }

    /// <summary>Codes a bilevel bitmap (diagonal stripes and a block: runs of every length) with the CCITT encoder of the TIFF encoder, and gets the strip.</summary>
    private static byte[] EncodeCcitt(TiffCompression compression)
    {
        var pixels = new Gray8[BitmapWidth * BitmapHeight];
        for (var y = 0; y < BitmapHeight; y++)
        {
            for (var x = 0; x < BitmapWidth; x++)
            {
                var black = (x + y) % 11 < 4 || (x > 30 && x < 50 && y > 5 && y < 18);
                pixels[(y * BitmapWidth) + x] = new Gray8(black ? (byte)0 : (byte)255);
            }
        }

        using var image = Image.ImportPixelData<Gray8>(pixels, BitmapWidth, BitmapHeight);
        using var stream = new MemoryStream();
        image.Save(stream, new TiffEncoder { Compression = compression, PixelLayout = TiffPixelLayout.Bilevel, RowsPerStrip = BitmapHeight });
        var file = stream.ToArray();

        // A little-endian classic TIFF with one strip: the offset (273) and the length (279) of the strip are in their entries
        var directory = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(4));
        var entryCount = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(directory));
        int? offset = null;
        int? length = null;
        for (var i = 0; i < entryCount; i++)
        {
            var entry = file.AsSpan(directory + 2 + (i * 12), 12);
            var value = BinaryPrimitives.ReadUInt16LittleEndian(entry[2..]) == 3 ? BinaryPrimitives.ReadUInt16LittleEndian(entry[8..]) : BinaryPrimitives.ReadInt32LittleEndian(entry[8..]);
            switch (BinaryPrimitives.ReadUInt16LittleEndian(entry))
            {
                case 273:
                    offset = value;
                    break;
                case 279:
                    length = value;
                    break;
            }
        }

        return file.AsSpan(offset ?? throw new InvalidOperationException("The TIFF file has no strip"), length ?? throw new InvalidOperationException("The TIFF file has no strip length")).ToArray();
    }

    /// <summary>A segment of page 1, with the segments of at most 256 it refers to (T.88, 7.2).</summary>
    private static byte[] Jbig2Segment(uint number, int type, byte[] data, params byte[] referred) => [(byte)(number >> 24), (byte)(number >> 16), (byte)(number >> 8), (byte)number, (byte)type, (byte)(referred.Length << 5), .. referred, 1, .. BigEndian((uint)data.Length), .. data];

    private static byte[] Jbig2PageInformation(int width, uint height, int flags) => [.. BigEndian((uint)width), .. BigEndian(height), 0, 0, 0, 0, 0, 0, 0, 0, (byte)flags, 0, 0];

    private static byte[] Jbig2RegionInfo(int width, int height, int x, int y, int combinationOperator) => [.. BigEndian((uint)width), .. BigEndian((uint)height), .. BigEndian((uint)x), .. BigEndian((uint)y), (byte)combinationOperator];

    private static byte[] BigEndian(uint value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    /// <summary>
    /// The input is a token: the parser of the short numbers gives the value, the kind and the sign of zero that the general
    /// parser gives, for the tokens it accepts and for those it leaves to the general parser.
    /// </summary>
    [FuzzTarget("pdf-numbers", MaxLength = 64)]
    [FuzzSeedSource(nameof(GetNumberSeeds))]
    [FuzzDictionary(nameof(NumberTokens))]
    internal static void Numbers(ReadOnlySpan<byte> token)
    {
        var parsed = PdfLexer.TryParseNumber(token, out var isInteger, out var integer, out var real);
        var expected = PdfLexer.TryParseAnyNumber(token, out var expectedIsInteger, out var expectedInteger, out var expectedReal);
        FuzzAssert.True(
            (parsed, isInteger, integer, BitConverter.DoubleToInt64Bits(real)) == (expected, expectedIsInteger, expectedInteger, BitConverter.DoubleToInt64Bits(expectedReal)),
            $"'{System.Text.Encoding.Latin1.GetString(token)}' is ({parsed}, {isInteger}, {integer}, {real}) instead of ({expected}, {expectedIsInteger}, {expectedInteger}, {expectedReal})");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetNumberSeeds()
    {
        string[] tokens = ["0", "-0", "-0.0", "1", "+12", "-.5", "3.25", "00012", "1e9", "9223372036854775807", "9223372036854775808", "-9223372036854775808", "0.000000000000000000001", "--1", "+-1", ".", "1.2.3", "123456789012345678901234"];
        foreach (var token in tokens)
        {
            yield return FuzzSeed.FromText(token, token);
        }
    }

    /// <summary>The input is PDF objects: parsing them one after another only throws <see cref="PdfException"/>, and always makes progress.</summary>
    [FuzzTarget("pdf-objects")]
    [FuzzSeedSource(nameof(GetObjectSeeds))]
    [FuzzDictionary(nameof(DocumentTokens))]
    internal static void ObjectParsing(ReadOnlySpan<byte> data)
    {
        var bytes = data.ToArray();
        var parser = new PdfObjectParser(new PdfLexer(bytes), new PdfIndirectObjectCollection(), 32);
        try
        {
            while (parser.Lexer.Position < bytes.Length)
            {
                var start = parser.Lexer.Position;
                parser.ParseObject();
                if (parser.Lexer.Position == start)
                    break;
            }
        }
        catch (PdfException)
        {
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetObjectSeeds()
    {
        yield return FuzzSeed.FromText("dictionary", "<< /A [1 2 3 0 R (s) <41> /N] /B << /C true >> >>");
        yield return FuzzSeed.FromText("values", "null true false -1 +2.5 .5 /Name#20 (a\\(b\\)c\\101) <414> [] <<>> 1 0 R");
        yield return FuzzSeed.FromText("nested", "[[[[<< /A [<< /B (x) >>] >>]]]]");
    }

    /// <summary>
    /// The input is the content stream of a page whose font shows Hebrew letters for the codes a to d, and points without
    /// width for the codes e and f: the text and the text layout agree, and the reordering of a line neither loses nor repeats
    /// a glyph, so each line is its glyphs and the spaces put between them. <see cref="RightToLeftOrder"/> checks the order.
    /// </summary>
    [FuzzTarget("pdf-right-to-left-text")]
    [FuzzSeedSource(nameof(GetRightToLeftTextSeeds))]
    [FuzzDictionary(nameof(ContentStreamTokens))]
    internal static void RightToLeftText(ReadOnlySpan<byte> content)
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.Letter);
        page.CreateContentBuilder().AppendRawContent(content);
        page.Resources![PdfNames.Font] = new PdfDictionary { [PdfName.Create("F1")] = document.Objects.Add(CreateHebrewFont(document)) };

        PdfTextLayout layout;
        string text;
        try
        {
            text = page.ExtractText();
            layout = page.ExtractTextLayout();
        }
        catch (PdfResourceLimitException)
        {
            return;
        }

        FuzzAssert.True(string.Equals(text, layout.Text, StringComparison.Ordinal), $"The text and the text layout differ: '{text}' and '{layout.Text}'");
        foreach (var line in layout.Lines)
        {
            var glyphs = RemoveWhiteSpace(string.Concat(line.Glyphs.Select(glyph => glyph.Text)));
            FuzzAssert.True(string.Equals(glyphs, RemoveWhiteSpace(line.Text), StringComparison.Ordinal), $"The line '{line.Text}' is not made of its glyphs '{glyphs}'");
        }

        static string RemoveWhiteSpace(string value) => string.Concat(value.Where(c => !char.IsWhiteSpace(c)));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetRightToLeftTextSeeds()
    {
        yield return FuzzSeed.FromText("adjusted", "BT /F1 10 Tf 150 700 Td [(a) 1112 (b) 1112 (c)] TJ ET");
        yield return FuzzSeed.FromText("moved-back", "BT /F1 10 Tf 150 700 Td (cba) Tj -50 0 Td (dc) Tj ET");
        yield return FuzzSeed.FromText("points", "BT /F1 10 Tf 1 0 0 1 150 700 Tm (a) Tj 1 0 0 1 153 700 Tm (e) Tj 1 0 0 1 144 700 Tm (b) Tj 1 0 0 1 146 700 Tm (fe) Tj ET");
        yield return FuzzSeed.FromText("replacement-text", "BT /F1 10 Tf 1 0 0 1 112 700 Tm (c) Tj /Span << /ActualText <FEFF05D005B8> >> BDC 1 0 0 1 109 700 Tm (e) Tj 1 0 0 1 106 700 Tm (a) Tj EMC 1 0 0 1 100 700 Tm (b) Tj ET");
        yield return FuzzSeed.FromText("mixed", "BT /F1 10 Tf 150 700 Td (12 ba \\(XY\\)) Tj 0 -12 Td (Next line) Tj ET");
    }
}
