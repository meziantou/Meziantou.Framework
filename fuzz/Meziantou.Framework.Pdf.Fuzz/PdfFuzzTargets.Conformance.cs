using System.Globalization;
using System.Text;
using System.Xml.Linq;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.Pdf.Conformance;
using Meziantou.Framework.Pdf.Metadata;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Fuzz;

public static partial class PdfFuzzTargets
{
    // The changes of the conversion that can change what the page shows: PDF/A does not allow what they remove
    private static readonly string[] VisiblePdfAChanges =
    [
        "Embedded a substitute of the standard font",
        "Turned off the interpolation of the images",
        "Removed the transfer functions",
        "Removed the automatic states of the optional content",
    ];

    /// <summary>
    /// The input is an option byte, then the XMP packet of a document without document information, saved as PDF/A-2 (bit
    /// 0 of <paramref name="options"/>) or PDF/A-4. The save keeps the title, the authors, the dates and the other values
    /// of the packet, a second save writes the same packet, and the information dictionary of the PDF/A-2 file has the
    /// values of the packet that it can hold.
    /// </summary>
    [FuzzTarget("pdf-xmp-information", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetXmpInformationSeeds))]
    [FuzzDictionary(nameof(XmpInformationTokens))]
    internal static void XmpInformationIsKept(byte options, string text)
    {
        var packet = Encoding.UTF8.GetBytes(text);
        var conformance = (options & 1) != 0 ? PdfAConformance.PdfA2B : PdfAConformance.PdfA4;
        var document = new PdfDocument { PdfAConformance = conformance };
        document.Pages.Add(PdfSize.A5);
        document.SetXmpMetadata(packet);
        var expected = XmpPacketWriter.Parse(packet) is { } parsed ? XmpInformation.Read(parsed) : new XmpInformation();

        var read = PdfDocument.Open(document.ToByteArray());
        var first = read.GetXmpMetadata()!;
        var saved = XmpPacketWriter.Parse(first);
        FuzzAssert.True(saved is not null, "The packet written is not well-formed");
        var actual = XmpInformation.Read(saved);
        Check(expected.Title, actual.Title, read.Information.Title);
        Check(expected.Author, actual.Author, read.Information.Author);
        Check(expected.Subject, actual.Subject, read.Information.Subject);
        Check(expected.Keywords, actual.Keywords, read.Information.Keywords);
        Check(expected.Producer, actual.Producer, read.Information.Producer);
        Check(expected.Creator, actual.Creator, read.Information.Creator);
        CheckDate(expected.CreationDate, actual.CreationDate, read.Information.CreationDate);
        CheckDate(expected.ModificationDate, actual.ModificationDate, read.Information.ModificationDate);

        // (the line breaks are written as line feeds: the second packet is the one that does not change)
        read.PdfAConformance = conformance;
        var again = PdfDocument.Open(read.ToByteArray());
        var second = again.GetXmpMetadata()!;
        again.PdfAConformance = conformance;
        FuzzAssert.True(PdfDocument.Open(again.ToByteArray()).GetXmpMetadata().AsSpan().SequenceEqual(second), "Another save changes the packet");
        if (!text.Contains('\r', StringComparison.Ordinal) && !text.Contains("&#", StringComparison.Ordinal))
        {
            FuzzAssert.True(first.AsSpan().SequenceEqual(second), "The second save changes the packet");
        }

        void Check(XElement? before, XElement? after, string? information)
        {
            FuzzAssert.Equal(Normalize(before?.ToString(SaveOptions.DisableFormatting)), Normalize(after?.ToString(SaveOptions.DisableFormatting)), "A value of the packet changed");
            FuzzAssert.Equal(conformance == PdfAConformance.PdfA2B ? Normalize(XmpInformation.GetText(before)) : null, Normalize(information), "The information does not have the value of the packet");
        }

        void CheckDate(XElement? before, XElement? after, DateTimeOffset? information)
        {
            // The information has no fraction of a second
            if (conformance == PdfAConformance.PdfA2B && XmpInformation.GetDate(before) is { } date)
            {
                FuzzAssert.Equal(date.AddTicks(-(date.Ticks % TimeSpan.TicksPerSecond)), information, "The information does not have the date of the packet");
                FuzzAssert.Equal(information, XmpInformation.GetDate(after), "The packet does not have the date of the information");
                return;
            }

            FuzzAssert.Equal(before?.Value, after?.Value, "A date of the packet changed");
            FuzzAssert.True(information is null, "The information has a date that the packet does not have");
        }

        static string? Normalize(string? value) => value?.Replace("&#xD;", "\r", StringComparison.Ordinal).ReplaceLineEndings("\n");
    }

    /// <summary>
    /// The input is a PDF file, converted to PDF/A-2b: the conversion reports what the checks of the save find, and the
    /// pages of a converted document show what they showed before, unless the conversion lists a change that is visible.
    /// </summary>
    [FuzzTarget("pdf-pdfa-conversion-rendering", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetPdfAConversionRenderingSeeds))]
    [FuzzDictionary(nameof(PdfAConversionTokens))]
    internal static void PdfAConversionRendering(ReadOnlySpan<byte> data)
    {
        var file = data.ToArray();
        try
        {
            var document = PdfDocument.Open(file, ReadOptions);
            var result = document.ConvertToPdfA(PdfAConformance.PdfA2B);
            document.PdfAConformance = PdfAConformance.PdfA2B;
            var errors = ConformanceWriter.Validate(document);
            FuzzAssert.True(errors.TrueForAll(error => result.Violations.Contains(error, StringComparer.Ordinal)), "The conversion does not report an error of the save");

            // A removed annotation of a type that PDF/A does not allow was visible, unlike a hidden one
            if (!result.Succeeded
                || result.Changes.Any(change => VisiblePdfAChanges.Any(visible => change.StartsWith(visible, StringComparison.Ordinal)))
                || result.Changes.Any(change => change.StartsWith("Removed the ", StringComparison.Ordinal) && change.EndsWith(" annotations", StringComparison.Ordinal)))
            {
                return;
            }

            var original = PdfDocument.Open(file, ReadOptions);
            var converted = PdfDocument.Open(document.ToByteArray(), ReadOptions);
            FuzzAssert.Equal(original.Pages.Count, converted.Pages.Count, "The conversion changed the number of pages");
            for (var i = 0; i < Math.Min(2, original.Pages.Count); i++)
            {
                using var before = Rendering.PdfRenderer.RenderPage(original.Pages[i], RenderOptions);
                using var after = Rendering.PdfRenderer.RenderPage(converted.Pages[i], RenderOptions);
                CheckSamePixels(before, after);
            }
        }
        catch (PdfException)
        {
        }
        catch (InvalidOperationException ex) when (IsObjectNumberExhausted(ex))
        {
            // The file uses the highest object numbers: no object can be added
        }

        static void CheckSamePixels(Image<Rgba32> before, Image<Rgba32> after)
        {
            // The rounding of the colors that go through a color space
            const int Tolerance = 2;
            FuzzAssert.Equal((before.Width, before.Height), (after.Width, after.Height), "The conversion changed the size of a page");
            for (var y = 0; y < before.Height; y++)
            {
                for (var x = 0; x < before.Width; x++)
                {
                    var (expected, actual) = (before.Frames[0][x, y], after.Frames[0][x, y]);
                    if (Math.Abs(expected.R - actual.R) > Tolerance || Math.Abs(expected.G - actual.G) > Tolerance || Math.Abs(expected.B - actual.B) > Tolerance || Math.Abs(expected.A - actual.A) > Tolerance)
                    {
                        FuzzAssert.Fail(string.Create(CultureInfo.InvariantCulture, $"The conversion changed the pixel ({x}, {y}) from {expected} to {actual}"));
                    }
                }
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetXmpInformationSeeds()
    {
        const string Start = "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\"><rdf:Description rdf:about=\"\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:xmp=\"http://ns.adobe.com/xap/1.0/\" xmlns:pdf=\"http://ns.adobe.com/pdf/1.3/\"";
        const string End = "</rdf:Description></rdf:RDF></x:xmpmeta>";
        const string Properties = "<dc:title><rdf:Alt><rdf:li xml:lang=\"x-default\">Title</rdf:li><rdf:li xml:lang=\"fr\">Titre</rdf:li></rdf:Alt></dc:title><dc:creator><rdf:Seq><rdf:li>Jane</rdf:li><rdf:li>John</rdf:li></rdf:Seq></dc:creator><dc:description><rdf:Alt><rdf:li xml:lang=\"x-default\">Line 1&#xD;&#xA;Line 2</rdf:li></rdf:Alt></dc:description><xmp:CreateDate>2026-01-02T03:04:05+02:00</xmp:CreateDate><xmp:ModifyDate>2026-01-02T03:04:05.678Z</xmp:ModifyDate>";
        foreach (var options in new byte[] { 0, 1 })
        {
            var suffix = options == 0 ? "-pdfa4" : "-pdfa2";
            yield return FuzzSeed.FromText("elements" + suffix, [options], Start + ">" + Properties + End);
            yield return FuzzSeed.FromText("attributes" + suffix, [options], Start + " pdf:Producer=\"Producer\" pdf:Keywords=\"a, b\" xmp:CreatorTool=\"Tool\" xmp:CreateDate=\"2026-01\" xmp:ModifyDate=\"yesterday\" dc:title=\"Title\">" + End);
            yield return FuzzSeed.FromText("custom-schema" + suffix, [options], Start + " xmlns:c=\"urn:custom\" c:Attribute=\"1\"><c:Element rdf:parseType=\"Resource\"><c:Value>2</c:Value></c:Element><pdf:Trapped>True</pdf:Trapped><dc:creator>Jane</dc:creator>" + End);
            yield return FuzzSeed.FromText("deep" + suffix, [options], Start + " xmlns:c=\"urn:custom\"><dc:title>Title</dc:title>" + CreateNestedElements("c:a", 120) + End);
            yield return FuzzSeed.FromText("too-deep" + suffix, [options], Start + " xmlns:c=\"urn:custom\"><dc:title>Title</dc:title>" + CreateNestedElements("c:a", 200) + End);
            yield return FuzzSeed.FromText("nested-packets" + suffix, [options], Start + ">" + Properties + "<dc:source><rdf:RDF><rdf:Description><dc:title>Inner</dc:title></rdf:Description></rdf:RDF></dc:source>" + End);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetPdfAConversionRenderingSeeds()
    {
        foreach (var seed in GetPdfAConversionLevelSeeds())
        {
            yield return seed;
        }

        const string Red = "/Type /XObject /Subtype /Form /BBox [0 0 50 50]";
        yield return ("hidden-annotations", CreatePdfASeed(
            "0 0 1 rg 60 60 20 20 re f",
            "<< >>",
            pageEntries: "/Annots [5 0 R 6 0 R 7 0 R 8 0 R]",
            catalogEntries: "/AcroForm << /Fields [6 0 R 7 0 R] >>",
            "<< /Type /Annot /Subtype /Stamp /Rect [0 0 50 50] /F 2 /AP << /N 9 0 R >> >>",
            "<< /Type /Annot /Subtype /Widget /FT /Tx /T (Text) /V (Value) /Rect [50 0 100 20] /F 34 /P 3 0 R /AP << /N 9 0 R >> >>",
            "<< /Type /Annot /Subtype /Widget /FT /Btn /T (Box) /V /Yes /AS /Yes /Rect [50 20 100 50] /F 2 /P 3 0 R /AP << /N << /Yes 9 0 R >> >> >>",
            "<< /Type /Annot /Subtype /Stamp /Rect [50 50 100 100] /F 4 /AP << /N 9 0 R >> >>",
            PdfASeedStream("1 0 0 rg 0 0 50 50 re f", Red)));
        yield return ("soft-mask", CreatePdfASeed(
            "/GS gs 1 0 0 rg 0 0 100 100 re f",
            "<< /ExtGState << /GS << /SMask << /S /Luminosity /G 5 0 R >> >> >> >>",
            pageEntries: "",
            catalogEntries: "",
            PdfASeedStream("0.5 g 0 0 50 100 re f 1 0 0 rg 50 0 50 100 re f BI /W 1 /H 1 /CS /G /BPC 8 /F /AHx ID 80> EI", "/Type /XObject /Subtype /Form /BBox [0 0 100 100] /Group << /S /Transparency /CS /DeviceRGB >> /Resources << >>")));
        yield return ("type3-font", CreatePdfASeed(
            "BT /T 10 Tf 10 10 Td (a) Tj /T 20 Tf (a) Tj ET",
            "<< /Font << /T 5 0 R >> >>",
            pageEntries: "",
            catalogEntries: "",
            "<< /Type /Font /Subtype /Type3 /FontBBox [0 0 1 1] /FontMatrix [1 0 0 1 0 0] /FirstChar 97 /LastChar 97 /Widths [1] /Encoding << /Type /Encoding /Differences [97 /a] >> /Resources << >> /CharProcs << /a 6 0 R >> >>",
            PdfASeedStream("1 0 d0 1 0 0 rg 0 0 1 1 re f", "")));

        // Each level of the actions has 10 references to the next one
        yield return ("chained-actions", CreatePdfASeed(
            "0 0 10 10 re f",
            "<< >>",
            pageEntries: "/Annots [5 0 R]",
            catalogEntries: "",
            [
                "<< /Type /Annot /Subtype /Link /Rect [0 0 10 10] /F 4 /A 6 0 R >>",
                .. Enumerable.Range(7, 30).Select(next => "<< /S /URI /URI (https://example.com) /Next [" + string.Join(' ', Enumerable.Repeat(next.ToString(CultureInfo.InvariantCulture) + " 0 R", 10)) + "] >>"),
                "<< /S /URI /URI (https://example.com) >>",
            ]));
        yield return ("split-content", Encoding.Latin1.GetBytes(Encoding.Latin1.GetString(CreatePdfASeed(
            "BI /W 1 /H 1 /CS /G /BPC 8 /I true",
            "<< >>",
            pageEntries: "",
            catalogEntries: "",
            PdfASeedStream("ID 0 EI", ""))).Replace("/Contents 4 0 R", "/Contents [4 0 R 5 0 R]", StringComparison.Ordinal)));
    }

    private static readonly string[] XmpInformationTokens =
    [
        "<rdf:RDF>", "</rdf:RDF>", "<rdf:Description>", "</rdf:Description>", "<rdf:Alt>", "</rdf:Alt>", "<rdf:Seq>", "</rdf:Seq>", "<rdf:Bag>", "</rdf:Bag>", "<rdf:li>", "</rdf:li>", "<rdf:li xml:lang=\"x-default\">", "xml:lang=\"en\"",
        "rdf:parseType=\"Resource\"", "<dc:title>", "</dc:title>", "<dc:creator>", "</dc:creator>", "<dc:description>", "</dc:description>", "<dc:format>", "<pdf:Keywords>", "</pdf:Keywords>", "<pdf:Producer>", "</pdf:Producer>", "<pdf:Trapped>", "</pdf:Trapped>",
        "<xmp:CreatorTool>", "</xmp:CreatorTool>", "<xmp:CreateDate>", "</xmp:CreateDate>", "<xmp:ModifyDate>", "</xmp:ModifyDate>", " dc:title=\"", " pdf:Producer=\"", " xmp:CreateDate=\"", "2026", "-01", "T03:04", ":05", ".678", "Z", "+02:00", "-14:00", "0001-01-01T00:00:00+14:00", "9999-12-31T23:59:59-14:00",
        "&#xD;", "&#xA;", "&amp;", "<![CDATA[", "]]>", "<!--", "-->", "<?pi?>", "xmlns:", "=\"http://purl.org/dc/elements/1.1/\"", "pdfaid:part=\"2\"", "<pdfaExtension:schemas>",
    ];
}
