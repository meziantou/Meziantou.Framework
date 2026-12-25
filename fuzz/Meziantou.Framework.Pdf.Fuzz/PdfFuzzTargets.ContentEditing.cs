using System.Globalization;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Pdf.Content;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Rendering;

namespace Meziantou.Framework.Pdf.Fuzz;

/// <summary>
/// The changes of the content, checked with what the page shows: a redacted page shows nothing in the area, and nothing it
/// did not show before; the image that replaces a hidden image is hidden. The marked content of a page tagged again, and the
/// compression of several scans.
/// </summary>
public static partial class PdfFuzzTargets
{
    // Without a background, a pixel that nothing paints is transparent
    private static readonly Rendering.PdfRenderOptions TransparentRenderOptions = new()
    {
        Dpi = 36,
        MaxOperations = 200_000,
        UseSystemFonts = false,
        Background = null,
        Configuration = new Imaging.ImageConfiguration { Limits = new Imaging.ImageResourceLimits { MaxFramePixels = 4_000_000 } },
    };

    private static readonly string[] MarkedContentTokens =
    [
        "BT /F1 10 Tf", "ET", "Tj", "TJ", "Td", "(text)", "BMC", "BDC", "EMC", "MP", "DP", "/P", "/Span", "/Artifact", "/OC", "/MC0", "/MC1",
        "<< /MCID 0 >>", "<< /MCID 1 >>", "<< /MCID 0 /ActualText (a) >>", "/Lang (en)", "/Im1 Do", "/Fm1 Do", "0 0 10 10 re", "f", "n", "q", "Q",
    ];

    /// <summary>
    /// The input is the content of a page that can have the marked content of a structure that the document lost. Once the
    /// document is tagged, an identifier is in one sequence of the content, the texts that a replacement text replaces are all
    /// in the structure or all artifacts, and the page shows the same.
    /// </summary>
    [FuzzTarget("pdf-auto-tag-content")]
    [FuzzSeedSource(nameof(GetMarkedContentSeeds))]
    [FuzzDictionary(nameof(MarkedContentTokens))]
    internal static void AutoTagContent(ReadOnlySpan<byte> data)
    {
        if (data.Length > 4096)
            return;

        var document = CreateRedactionDocument(data.ToArray());
        document.Pages[0].Resources![PdfNames.Properties] = new PdfDictionary
        {
            [PdfName.Create("MC0")] = document.Objects.Add(new PdfDictionary { [PdfNames.Type] = PdfName.Create("OCG"), [PdfName.Create("Name")] = PdfString.FromText("Layer") }),
            [PdfName.Create("MC1")] = new PdfDictionary { [PdfNames.MCID] = PdfInteger.Get(1) },
        };
        try
        {
            using var before = document.Pages[0].Render(TransparentRenderOptions);
            document.AutoTag();
            var read = PdfDocument.Open(document.ToByteArray(), ReadOptions);
            CheckMarkedContentIdentifiers(read.Pages[0]);
            CheckReplacedTexts(read.Pages[0]);
            using var after = read.Pages[0].Render(TransparentRenderOptions);
            FuzzAssert.True(Pixels(after).AsSpan().SequenceEqual(Pixels(before)), "Tagging the document changed what its page shows");
        }
        catch (PdfException)
        {
        }
    }

    /// <summary>Checks that the operators whose text is replaced by the same <c>/ActualText</c> are all in the structure, or are all artifacts.</summary>
    private static void CheckReplacedTexts(PdfPage page)
    {
        var properties = page.Resources?.Get<PdfDictionary>(PdfNames.Properties);
        var reader = new ContentStreamReader(page.GetContentData());
        var operands = new List<PdfObject>();
        var sequences = new List<(bool IsReplaced, bool IsTagged)>();
        bool? isTagged = null;
        while (reader.TryRead(operands, out var name))
        {
            switch (name)
            {
                case "BMC":
                    sequences.Add(default);
                    break;
                case "BDC":
                    var list = operands.Count != 2 ? null : operands[1] as PdfDictionary ?? (operands[1] is PdfName key ? properties?.Get<PdfDictionary>(key) : null);
                    sequences.Add((list?.GetResolved(PdfNames.ActualText) is PdfString, list?.ContainsKey(PdfNames.MCID) is true));
                    break;
                case "EMC" when sequences.Count > 0:
                    sequences.RemoveAt(sequences.Count - 1);
                    if (!sequences.Exists(sequence => sequence.IsReplaced))
                    {
                        isTagged = null;
                    }

                    break;
                case "Tj" or "TJ" or "'" or "\"" when sequences.Exists(sequence => sequence.IsReplaced):
                    var value = sequences.Exists(sequence => sequence.IsTagged);
                    FuzzAssert.True(isTagged is null || isTagged == value, "Only a part of the text that a replacement text replaces is in the structure");
                    isTagged = value;
                    break;
            }
        }
    }

    /// <summary>
    /// Adds a structure whose elements have the XObjects of the page as their content: the images with an object reference
    /// (14.7.5.3), and the forms with a reference to their marked content (14.7.5.2).
    /// </summary>
    private static void AddStructure(PdfDocument document)
    {
        var page = document.Pages[0];
        var root = new PdfDictionary { [PdfNames.Type] = PdfNames.StructTreeRoot };
        var rootReference = document.Objects.Add(root);
        var kids = new PdfArray();
        var numbers = new PdfArray();
        foreach (var (_, value) in page.Resources!.Get<PdfDictionary>(PdfNames.XObject)!)
        {
            var stream = (PdfStream)PdfReference.ResolveIfReference(value);
            var isImage = stream.Dictionary.GetName(PdfNames.Subtype) == PdfNames.Image;
            var content = new PdfDictionary { [PdfNames.Type] = PdfName.Create(isImage ? "OBJR" : "MCR"), [PdfName.Create(isImage ? "Obj" : "Stm")] = value, [PdfName.Create("Pg")] = page.Reference! };
            if (!isImage)
            {
                content[PdfNames.MCID] = PdfInteger.Get(0);
            }

            var element = document.Objects.Add(new PdfDictionary
            {
                [PdfNames.Type] = PdfName.Create("StructElem"),
                [PdfName.Create("S")] = PdfName.Create(isImage ? "Figure" : "P"),
                [PdfName.Create("P")] = rootReference,
                [PdfNames.K] = isImage ? new PdfArray(content) : content,
            });
            var key = PdfInteger.Get(kids.Count);
            stream.Dictionary[PdfName.Create(isImage ? "StructParent" : "StructParents")] = key;
            numbers.Add(key);
            numbers.Add(isImage ? element : new PdfArray(element));
            kids.Add(element);
        }

        root[PdfNames.K] = kids;
        root[PdfName.Create("ParentTree")] = new PdfDictionary { [PdfName.Create("Nums")] = numbers };
        root[PdfName.Create("ParentTreeNextKey")] = PdfInteger.Get(kids.Count);
        document.Catalog[PdfNames.StructTreeRoot] = rootReference;
    }

    /// <summary>Gets the number of images and forms in the file of a document, with its structure or without it.</summary>
    private static int CountXObjects(PdfDocument document, bool withStructure)
    {
        var read = PdfDocument.Open(document.ToByteArray(), ReadOptions);
        if (!withStructure)
        {
            read.Catalog.Remove(PdfNames.StructTreeRoot);
            read = PdfDocument.Open(read.ToByteArray(), ReadOptions);
        }

        return read.Objects.GetReferences().Count(reference => reference.Resolve() is PdfStream stream && stream.Dictionary.ContainsKey(PdfNames.Subtype));
    }

    /// <summary>Checks that each marked-content identifier of the content of a page is used once (14.7.5.1).</summary>
    private static void CheckMarkedContentIdentifiers(PdfPage page)
    {
        var identifiers = new HashSet<long>();
        var properties = page.Resources?.Get<PdfDictionary>(PdfNames.Properties);
        var reader = new ContentStreamReader(page.GetContentData());
        var operands = new List<PdfObject>();
        while (reader.TryRead(operands, out var name))
        {
            if (name != "BDC" || operands.Count != 2)
                continue;

            var list = operands[1] as PdfDictionary ?? (operands[1] is PdfName key ? properties?.Get<PdfDictionary>(key) : null);
            if (list?.GetResolved(PdfNames.MCID) is PdfInteger identifier)
            {
                FuzzAssert.True(identifiers.Add(identifier.Value), string.Create(CultureInfo.InvariantCulture, $"The content has the marked-content identifier {identifier.Value} twice"));
            }
        }
    }

    /// <summary>
    /// The input is the content of the page of <c>pdf-redaction</c>, whose image is in an optional content group that is
    /// hidden, and is the content of a structure element. The image is replaced, on the page or in the document, or removed:
    /// the page shows the same, and the structure does not keep an image that the page does not paint.
    /// </summary>
    [FuzzTarget("pdf-hidden-image-edit")]
    [FuzzSeedSource(nameof(GetRedactionSeeds))]
    [FuzzDictionary(nameof(RedactionTokens))]
    internal static void HiddenImageEdit(ReadOnlySpan<byte> data)
    {
        // The renderer does not show the resources a form takes from the content that paints it: its edited copy has them
        if (data.Length > 4096 || data.IndexOf("Fm2"u8) >= 0 || data.IndexOf("Fm3"u8) >= 0)
            return;

        var document = CreateRedactionDocument(data.ToArray());
        var group = document.Objects.Add(new PdfDictionary { [PdfNames.Type] = PdfName.Create("OCG"), [PdfName.Create("Name")] = PdfString.FromText("Layer") });
        document.Catalog[PdfName.Create("OCProperties")] = new PdfDictionary
        {
            [PdfName.Create("OCGs")] = new PdfArray(group),
            [PdfName.Create("D")] = new PdfDictionary { [PdfName.Create("OFF")] = new PdfArray(group) },
        };
        document.Pages[0].Resources!.Get<PdfDictionary>(PdfNames.XObject)!.Get<PdfStream>(PdfName.Create("Im1"))!.Dictionary[PdfName.Create("OC")] = group;

        // The forms that the content does not paint would keep the image
        var xobjects = document.Pages[0].Resources!.Get<PdfDictionary>(PdfNames.XObject)!;
        xobjects.Remove(PdfName.Create("Fm1"));
        xobjects.Remove(PdfName.Create("Fm2"));
        xobjects.Remove(PdfName.Create("Fm3"));
        AddStructure(document);
        try
        {
            var page = document.Pages[0];
            var occurrence = page.GetImages().FirstOrDefault(image => !image.IsInline);
            if (occurrence is null)
                return;

            using var before = page.Render(TransparentRenderOptions);
            var replacement = PdfImage.FromBilevel([0], 1, 1);
            switch (data.Length % 4)
            {
                case 0:
                    page.RemoveImage(occurrence);
                    break;
                case 1:
                    document.ReplaceImage(occurrence.Reference!, replacement);
                    break;
                case 2:
                    FuzzAssert.True(document.RemoveImage(occurrence.Reference!) > 0, "The image is not removed from the page that paints it");
                    FuzzAssert.True(page.GetImages().All(image => image.IsInline), "The page still paints the image");
                    break;
                default:
                    // The clip of Fill is a path: it ends the path of a content that paints an image inside a path object, which
                    // is not valid (8.2)
                    var fit = (PdfImageFit)(data.Length % 3);
                    page.ReplaceImage(occurrence, replacement, fit == PdfImageFit.Fill && ConstructsPath(page) ? PdfImageFit.Stretch : fit);
                    break;
            }

            FuzzAssert.Equal(CountXObjects(document, withStructure: false), CountXObjects(document, withStructure: true), "The structure keeps an image that the page does not paint");

            using var after = PdfDocument.Open(document.ToByteArray(), ReadOptions).Pages[0].Render(TransparentRenderOptions);
            var pixelsBefore = Pixels(before);
            var pixelsAfter = Pixels(after);
            for (var i = 0; i < pixelsBefore.Length; i++)
            {
                // The edited content has its numbers rounded to six decimals
                FuzzAssert.True(Math.Abs(pixelsBefore[i].A - pixelsAfter[i].A) <= 16 && Math.Abs(pixelsBefore[i].R - pixelsAfter[i].R) <= 16, "The edit of a hidden image changed what the page shows");
            }
        }
        catch (PdfException)
        {
        }
        catch (ArgumentException ex) when (ex.ParamName == "value" && ex.Message.Contains("finite", StringComparison.Ordinal))
        {
            // A displacement beyond the numbers of a file
        }
    }

    private static bool ConstructsPath(PdfPage page)
    {
        var reader = new ContentStreamReader(page.GetContentData());
        var operands = new List<PdfObject>();
        while (reader.TryRead(operands, out var name))
        {
            if (name is "m" or "l" or "c" or "v" or "y" or "re")
                return true;
        }

        return false;
    }

    /// <summary>
    /// The input is scans of up to 612 x 612 pixels, and the pages that paint them, each at several places: the count of the
    /// images of each page grows by one for each placement replaced, the placements of a scan at a size paint the same
    /// images, and the document is not larger.
    /// </summary>
    [FuzzTarget("pdf-scans-compression", MaxLength = 4096)]
    [FuzzSeedSource(nameof(GetScansCompressionSeeds))]
    internal static void ScansCompression(ReadOnlySpan<byte> data)
    {
        if (data.Length < 8)
            return;

        var document = new PdfDocument();
        var scans = new PdfImage[1 + (data[0] % 2)];
        for (var i = 0; i < scans.Length; i++)
        {
            scans[i] = CreateScan(100 + (data[1 + i] * 2), 100 + (data[3 + i] * 2), data[8..].ToArray(), i);
        }

        var placements = new List<List<int>>();
        for (var i = 0; i < 1 + (data[5] % 3); i++)
        {
            var builder = document.Pages.Add(new PdfSize(200, 200)).CreateContentBuilder();
            var list = new List<int>();
            for (var j = 0; j < 1 + ((data[6] >> (2 * i)) % 3); j++)
            {
                var scan = (i + j + data[7]) % scans.Length;
                list.Add(scan);
                builder.DrawImage(scans[scan], 0, j * 60, 200, 60);
            }

            placements.Add(list);
        }

        var bytes = document.ToByteArray();
        var read = PdfDocument.Open(bytes, ReadOptions);
        var count = read.CompressScannedImages(new PdfScanCompressionOptions { MinPageCoverage = 0.2, BackgroundResolution = 100, ForegroundResolution = 50 });
        var saved = read.ToByteArray();
        read = PdfDocument.Open(saved, ReadOptions);
        var total = 0;
        var layers = new Dictionary<int, HashSet<PdfReference>>();
        for (var i = 0; i < placements.Count; i++)
        {
            var images = read.Pages[i].GetImages();
            total += images.Count - placements[i].Count;

            // The images are in the order of the placements: one, or a background and a foreground with a mask
            var index = 0;
            foreach (var scan in placements[i])
            {
                FuzzAssert.True(index < images.Count, "A placement is not painted");
                var replaced = index + 1 < images.Count && images[index + 1].Dictionary.ContainsKey(PdfNames.Mask);
                if (!layers.TryGetValue(scan, out var references))
                {
                    references = [];
                    layers.Add(scan, references);
                }

                references.Add(images[index].Reference!);
                index += replaced ? 2 : 1;
            }

            FuzzAssert.Equal(images.Count, index, "The page paints other images");
        }

        FuzzAssert.Equal(count, total, "The pages do not have an image more for each scan replaced");
        FuzzAssert.True(layers.Values.All(references => references.Count == 1), "The placements of a scan do not paint the same image");

        // The names, the operators and the dictionaries of the new images
        FuzzAssert.True(saved.Length < bytes.Length + 4096, string.Create(CultureInfo.InvariantCulture, $"The compressed document has {saved.Length} bytes, more than the {bytes.Length} before"));
    }

    private static PdfImage CreateScan(int width, int height, byte[] blocks, int offset)
    {
        using var scan = new Imaging.Image<Imaging.Rgba32>(width, height);
        scan.Frames[0].ProcessPixelRows(rows =>
        {
            for (var y = 0; y < rows.Height; y++)
            {
                var row = rows.GetRowSpan(y);
                for (var x = 0; x < row.Length; x++)
                {
                    // Blocks of 3 pixels, and a light noise so that the scan does not compress without loss
                    var value = blocks.Length == 0 ? (byte)240 : blocks[((y / 3 * ((width + 2) / 3)) + (x / 3) + offset) % blocks.Length];
                    row[x] = new Imaging.Rgba32(value, (byte)(value ^ (((x * 7) + (y * 13)) % 11 & 3)), (byte)(value ^ 0x08), 255);
                }
            }
        });

        return PdfImage.FromImage(scan);
    }

    /// <summary>Gets which pixels a page paints, and how opaque they are.</summary>
    private static byte[] RenderAlpha(PdfPage page)
    {
        using var image = page.Render(TransparentRenderOptions);
        return Array.ConvertAll(Pixels(image), pixel => pixel.A);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetMarkedContentSeeds()
    {
        string[] seeds =
        [
            "/H1 << /MCID 1 >> BDC BT /F1 18 Tf 20 150 Td (Title) Tj ET EMC /P << /MCID 0 >> BDC BT /F1 10 Tf 20 100 Td (Body) Tj ET EMC",
            "/OC /MC0 BDC /P /MC1 BDC BT /F1 10 Tf 20 100 Td (Body) Tj ET EMC EMC",
            "/Span << /MCID 0 /ActualText (text) >> BDC BT /F1 10 Tf 20 100 Td (te) Tj (xt) Tj ET EMC",
            "/Artifact << /Type /Pagination >> BDC /Span << /Lang (en) >> BDC BT /F1 10 Tf 20 100 Td (text) Tj ET EMC EMC EMC",
            "/Artifact BMC 0 0 m 100 0 l S EMC /P << /MCID 0 >> BDC 0 0 10 10 re f BT /F1 10 Tf 20 100 Td (text) Tj ET",
            "/Figure << /MCID 0 >> BDC q 50 0 0 50 20 20 cm /Im1 Do Q /Fm1 Do EMC /P << /MCID 0 >> BDC EMC",
        ];
        return seeds.Select((seed, index) => FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"marked-content-{index}"), seed));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetScansCompressionSeeds()
    {
        byte[] text = [240, 240, 30, 240, 240, 240, 30, 30, 240, 240, 240, 240, 240, 240, 235, 235, 240];
        yield return ("scans-one-page", [1, 100, 150, 100, 150, 0, 2, 0, .. text]);
        yield return ("scans-three-pages", [0, 255, 0, 255, 0, 2, 0, 0, .. text]);
        yield return ("scans-two-scans", [1, 60, 200, 90, 30, 2, 0b011001, 1, .. text]);
        yield return ("scans-dots", [0, 200, 200, 200, 200, 1, 1, 0, 10, 240, 10, 10, 10]);
        yield return ("scans-blank", [0, 100, 100, 100, 100, 1, 1, 0]);
    }

    /// <summary>
    /// The input is the content of the page of <c>pdf-redaction</c>. The page that loses the content of an area paints
    /// nothing in it, and nothing where it painted nothing: a text that loses its glyphs still clips what follows it, and a
    /// path is cut out of all the areas.
    /// </summary>
    [FuzzTarget("pdf-redaction-rendering")]
    [FuzzSeedSource(nameof(GetRedactionSeeds))]
    [FuzzDictionary(nameof(RedactionTokens))]
    internal static void RedactionRendering(ReadOnlySpan<byte> data)
    {
        if (data.Length > 4096)
            return;

        PdfRectangle[] areas = [new(20, 20, 60, 120), new(100, 100, 130, 150)];
        // The renderer does not show the resources a form takes from the content that paints it (/Fm3, which /Fm2 paints too): the
        // redacted copy of the form has them
        var inheritsResources = data.IndexOf("Fm2"u8) >= 0 || data.IndexOf("Fm3"u8) >= 0;

        // The outlines of the glyphs are flattened for the resolution of the page: with a stroke wider than the glyph, the
        // corners this makes have miters that the outline does not have
        var strokesText = data.IndexOf("Tr"u8) >= 0 && data.IndexOf("w"u8) >= 0;
        var document = CreateRedactionDocument(data.ToArray());
        try
        {
            using var before = document.Pages[0].Render(TransparentRenderOptions);
            document.Pages[0].Redact(areas, new PdfRedactionOptions { FillColor = null });
            using var after = PdfDocument.Open(document.ToByteArray(), ReadOptions).Pages[0].Render(TransparentRenderOptions);
            var pixelsBefore = Pixels(before);
            var pixelsAfter = Pixels(after);
            FuzzAssert.Equal(pixelsBefore.Length, pixelsAfter.Length, "The page has another size");
            for (var i = 0; i < pixelsAfter.Length; i++)
            {
                if (pixelsAfter[i].A <= 8)
                    continue;

                // The pixels inside the areas, without those of their edges
                var x = i % after.Width;
                var y = after.Height - 1 - (i / after.Width);
                FuzzAssert.False(!strokesText && Array.Exists(areas, area => x >= (area.Left / 2) + 1 && x < (area.Right / 2) - 1 && y >= (area.Bottom / 2) + 1 && y < (area.Top / 2) - 1), string.Create(CultureInfo.InvariantCulture, $"The page paints the pixel ({x}, {y}) of a redacted area"));
                FuzzAssert.True(inheritsResources || pixelsBefore[i].A > 0, string.Create(CultureInfo.InvariantCulture, $"The redacted page paints the pixel ({x}, {y}), which the page did not paint"));
            }
        }
        catch (PdfException)
        {
        }
        catch (ArgumentException ex) when (ex.ParamName == "value" && ex.Message.Contains("finite", StringComparison.Ordinal))
        {
            // A displacement of a removed glyph beyond the numbers of a file
        }
    }
}
