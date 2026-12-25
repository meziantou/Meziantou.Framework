using System.Globalization;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Fuzz;

/// <summary>
/// The editing of the content: a replaced text is no longer found and its replacement is; a replaced image is painted in
/// place of the image; a conversion of the colors to a color space changes nothing the second time; the compression of a
/// scan gives a mask of the size of the scan.
/// </summary>
public static partial class PdfFuzzTargets
{
    // The letters a replacement is made of: one that the needle does not have
    private const string ReplacementLetters = "QZXJ";

    private static readonly string[] ColorTokens =
    [
        "g", "G", "rg", "RG", "k", "K", "cs", "CS", "sc", "SC", "scn", "SCN", "sh", "Do", "q", "Q", "cm", "re", "f", "S", "BI", "ID", "EI",
        "/DeviceGray", "/DeviceRGB", "/DeviceCMYK", "/Pattern", "/CS0", "/CS1", "/CS2", "/CS3", "/CS4", "/P1", "/Sh1", "/Im1", "/Fm1",
        "/W 1 /H 1 /BPC 8 /CS /RGB", "/CS /G", "/CS /CMYK", "/IM true", "0", "1", "0.5", "-1", "2",
    ];

    /// <summary>
    /// The input is a document. A word of its text is replaced by a letter it does not have: the word is found fewer times on
    /// each page by the number of matches replaced there, and the replaced and skipped matches are those the search found.
    /// </summary>
    [FuzzTarget("pdf-text-replace", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetTextSearchSeeds))]
    [FuzzDictionary(nameof(TextSearchTokens))]
    internal static void TextReplace(ReadOnlySpan<byte> data)
    {
        PdfDocument document;
        string? needle = null;
        try
        {
            document = PdfDocument.Open(data.ToArray(), ReadOptions);
            if (document.Pages.Count > MaxSearchedPages)
                return;

            for (var i = 0; i < document.Pages.Count && needle is null; i++)
            {
                using var index = TextSearchIndex.Create(document.Pages[i], i, PdfTextSearchOptions.Default);
                needle = GetNeedles(index.Text).Where(item => item.IsWord).Select(item => item.Value).FirstOrDefault();
            }
        }
        catch (PdfException)
        {
            return;
        }

        // A replacement text is the text of the glyphs it covers, whatever they become
        if (needle is null || data.IndexOf("ActualText"u8) >= 0)
            return;

        // A word that has all the letters is not replaced: the replacement must not be found where the word was
        var letter = ReplacementLetters.FirstOrDefault(candidate => !needle.Contains(candidate, StringComparison.Ordinal));
        if (letter == default)
            return;

        var replacement = letter.ToString();
        try
        {
            var before = new int[document.Pages.Count];
            for (var i = 0; i < before.Length; i++)
            {
                before[i] = document.Pages[i].FindText(needle).Count();
            }

            var fit = (PdfTextReplacementFit)(data.Length % 3);
            var result = document.ReplaceText(needle, replacement, options: new PdfTextReplaceOptions { Fit = fit });
            FuzzAssert.Equal(before.Sum(), result.ReplacedMatches.Count + result.SkippedMatches.Count, "The replaced and skipped matches are not the matches of the search");

            var read = PdfDocument.Open(document.ToByteArray(), ReadOptions);
            for (var i = 0; i < before.Length; i++)
            {
                var replaced = result.ReplacedMatches.Count(match => match.PageIndex == i);
                var after = read.Pages[i].FindText(needle).Count();
                FuzzAssert.True(after <= before[i] - replaced, string.Create(CultureInfo.InvariantCulture, $"The page {i} has {after} matches of '{needle}' after {replaced} of {before[i]} were replaced"));
            }
        }
        catch (PdfException)
        {
        }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("No object number", StringComparison.Ordinal))
        {
            // The document uses the last object number: the edited content needs a new object
        }
        catch (ArgumentException ex) when (ex.ParamName == "value" && ex.Message.Contains("finite", StringComparison.Ordinal))
        {
            // A displacement beyond the numbers of a file
        }
    }

    /// <summary>
    /// The input is the content of a page with an image, forms and fonts. The first image the page paints is replaced by an
    /// image of one pixel, which the page then paints; the last one is removed, and the page paints fewer images. The text of
    /// the forms can be deleted first. The images and the forms are the content of structure elements, which do not keep in the
    /// file those that the page does not paint.
    /// </summary>
    [FuzzTarget("pdf-image-edit")]
    [FuzzSeedSource(nameof(GetRedactionSeeds))]
    [FuzzDictionary(nameof(RedactionTokens))]
    internal static void ImageEdit(ReadOnlySpan<byte> data)
    {
        if (data.Length > 4096)
            return;

        var document = CreateRedactionDocument(data.ToArray());
        AddStructure(document);
        try
        {
            var page = document.Pages[0];
            if (data.Length % 2 == 0)
            {
                document.DeleteText("form");
                CheckStructure();
            }

            var images = page.GetImages();
            if (images.Count == 0)
                return;

            var replacement = PdfImage.FromBilevel([0], 1, 1);
            if (page.ReplaceImage(images[0], replacement, (PdfImageFit)(data.Length % 3)))
            {
                var read = PdfDocument.Open(document.ToByteArray(), ReadOptions).Pages[0];
                FuzzAssert.True(read.GetImages().Any(image => !image.IsInline && image.Width == 1 && image.BitsPerComponent == 1), "The page does not paint the replacement image");
            }

            // The form /Fm2 paints itself: a copy of it, which loses an image, paints the original, whose images the
            // painting of /Fm2 in /Fm2 did not show
            var count = page.GetImages().Count;
            if (page.RemoveImage(page.GetImages()[^1]) && data.IndexOf("Fm2"u8) < 0)
            {
                var read = PdfDocument.Open(document.ToByteArray(), ReadOptions).Pages[0];
                FuzzAssert.True(read.GetImages().Count < count, "The page paints as many images after one is removed");
            }

            CheckStructure();
        }
        catch (PdfException)
        {
        }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("No object number", StringComparison.Ordinal))
        {
        }
        catch (ArgumentException ex) when (ex.ParamName == "value" && ex.Message.Contains("finite", StringComparison.Ordinal))
        {
        }

        void CheckStructure() => FuzzAssert.Equal(CountXObjects(document, withStructure: false), CountXObjects(document, withStructure: true), "The structure keeps a form or an image that the page does not paint");
    }

    /// <summary>
    /// The input is the content of a page with color spaces, a pattern, a shading, an image and a form. Its colors are
    /// converted to a device color space, then converted again: the second conversion changes nothing, and the document
    /// is read back. The converted page paints the same pixels, with other colors.
    /// </summary>
    [FuzzTarget("pdf-color-conversion")]
    [FuzzSeedSource(nameof(GetColorConversionSeeds))]
    [FuzzDictionary(nameof(ColorTokens))]
    internal static void ColorConversion(ReadOnlySpan<byte> data)
    {
        if (data.Length > 4096)
            return;

        var target = (PdfDeviceColorSpace)(data.Length % 3);
        var options = new PdfColorConversionOptions { PreserveSpotColors = data.Length % 2 == 0, PreserveBlack = data.Length % 5 != 0 };
        var document = CreateColorDocument(data.ToArray());
        try
        {
            var before = RenderAlpha(document.Pages[0]);
            document.ConvertColors(target, options);
            var read = PdfDocument.Open(document.ToByteArray(), ReadOptions);
            FuzzAssert.True(RenderAlpha(read.Pages[0]).AsSpan().SequenceEqual(before), "The converted page does not paint the same shapes");
            var again = read.ConvertColors(target, options);
            FuzzAssert.Equal(0, again.ContentStreamCount, "The second conversion changes a content stream");
            FuzzAssert.Equal(0, again.ImageCount, "The second conversion changes an image");
            FuzzAssert.Equal(0, again.ShadingCount, "The second conversion changes a shading");
            FuzzAssert.Equal(0, again.AnnotationCount, "The second conversion changes an annotation");
        }
        catch (PdfException)
        {
        }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("No object number", StringComparison.Ordinal))
        {
        }
    }

    /// <summary>
    /// The input is a scan: its size, then the gray levels of its blocks of pixels. Compressed as mixed raster content, the
    /// page paints a background and a foreground whose mask has the size of the scan.
    /// </summary>
    [FuzzTarget("pdf-scan-compression", MaxLength = 4096)]
    [FuzzSeedSource(nameof(GetScanCompressionSeeds))]
    internal static void ScanCompression(ReadOnlySpan<byte> data)
    {
        if (data.Length < 3)
            return;

        var width = 100 + (data[0] % 64);
        var height = 100 + (data[1] % 64);
        var blocks = data[2..].ToArray();
        using var scan = new Imaging.Image<Imaging.Rgba32>(width, height);
        scan.Frames[0].ProcessPixelRows(rows =>
        {
            for (var y = 0; y < rows.Height; y++)
            {
                var row = rows.GetRowSpan(y);
                for (var x = 0; x < row.Length; x++)
                {
                    // Blocks of 4 pixels: the lines of text, the dots and the areas the data draws
                    var value = blocks[((y / 4 * ((width + 3) / 4)) + (x / 4)) % blocks.Length];
                    row[x] = new Imaging.Rgba32(value, value, (byte)(value ^ 0x10), 255);
                }
            }
        });

        var document = new PdfDocument();
        document.Pages.Add(new PdfSize(width * 72 / 300.0, height * 72 / 300.0)).CreateContentBuilder().DrawImage(PdfImage.FromImage(scan), 0, 0, width * 72 / 300.0, height * 72 / 300.0);
        var page = PdfDocument.Open(document.ToByteArray(), ReadOptions).Pages[0];
        var count = page.CompressScannedImages(new PdfScanCompressionOptions { BackgroundResolution = 100, ForegroundResolution = 50 });
        if (count == 0)
        {
            FuzzAssert.Equal(1, page.GetImages().Count, "The scan is not painted when it is not compressed");
            return;
        }

        var images = PdfDocument.Open(page.Document.ToByteArray(), ReadOptions).Pages[0].GetImages();
        FuzzAssert.Equal(2, images.Count, "The page does not paint a background and a foreground");
        var mask = images[1].Dictionary.GetResolved(PdfNames.Mask) as PdfStream;
        FuzzAssert.True(mask is not null, "The foreground has no mask");
        FuzzAssert.Equal(width, (int)mask.Dictionary.GetInteger(PdfNames.Width, 0), "The mask does not have the width of the scan");
        FuzzAssert.Equal(height, (int)mask.Dictionary.GetInteger(PdfNames.Height, 0), "The mask does not have the height of the scan");
        FuzzAssert.Equal((width + 7) / 8 * height, mask.GetDecodedData().Length, "The mask does not decode to the rows of the scan");
    }

    /// <summary>A one-page document of 200 x 200 points whose content is the input, with color spaces, a pattern, a shading, an RGB image, a form with a group, and an annotation with a color.</summary>
    private static PdfDocument CreateColorDocument(byte[] content)
    {
        var document = new PdfDocument();
        var tint = document.Objects.Add(new PdfDictionary
        {
            [PdfName.Create("FunctionType")] = PdfInteger.Get(2),
            [PdfName.Create("Domain")] = PdfArray.FromNumbers(0, 1),
            [PdfName.Create("C0")] = PdfArray.FromNumbers(0, 0, 0, 0),
            [PdfName.Create("C1")] = PdfArray.FromNumbers(0, 0.2, 1, 0.1),
            [PdfName.Create("N")] = PdfInteger.Get(1),
        });
        var colorSpaces = new PdfDictionary
        {
            [PdfName.Create("CS0")] = new PdfArray(PdfName.Create("Separation"), PdfName.Create("Gold"), PdfNames.DeviceCMYK, tint),
            [PdfName.Create("CS1")] = new PdfArray(PdfName.Create("Lab"), new PdfDictionary { [PdfName.Create("WhitePoint")] = PdfArray.FromNumbers(0.9505, 1, 1.089) }),
            [PdfName.Create("CS2")] = new PdfArray(PdfName.Create("Indexed"), PdfNames.DeviceRGB, PdfInteger.Get(1), new PdfString([255, 0, 0, 0, 0, 255], isHexadecimal: true)),
            [PdfName.Create("CS3")] = new PdfArray(PdfName.Create("Pattern"), PdfNames.DeviceRGB),
            [PdfName.Create("CS4")] = new PdfArray(PdfName.Create("DeviceN"), new PdfArray(PdfName.Create("Cyan"), PdfName.Create("Spot")), PdfNames.DeviceCMYK, tint),
        };
        var shading = new PdfDictionary
        {
            [PdfName.Create("ShadingType")] = PdfInteger.Get(2),
            [PdfNames.ColorSpace] = PdfNames.DeviceRGB,
            [PdfName.Create("Coords")] = PdfArray.FromNumbers(0, 0, 200, 0),
            [PdfName.Create("Function")] = new PdfDictionary
            {
                [PdfName.Create("FunctionType")] = PdfInteger.Get(2),
                [PdfName.Create("Domain")] = PdfArray.FromNumbers(0, 1),
                [PdfName.Create("C0")] = PdfArray.FromNumbers(1, 0, 0),
                [PdfName.Create("C1")] = PdfArray.FromNumbers(0, 0, 1),
                [PdfName.Create("N")] = PdfInteger.Get(1),
            },
        };
        var pattern = document.Objects.Add(new PdfStream(
            new PdfDictionary
            {
                [PdfName.Create("PatternType")] = PdfInteger.Get(1),
                [PdfName.Create("PaintType")] = PdfInteger.Get(2),
                [PdfName.Create("TilingType")] = PdfInteger.Get(1),
                [PdfName.Create("BBox")] = PdfArray.FromNumbers(0, 0, 10, 10),
                [PdfName.Create("XStep")] = PdfInteger.Get(10),
                [PdfName.Create("YStep")] = PdfInteger.Get(10),
                [PdfNames.Resources] = new PdfDictionary(),
            },
            "0 0 5 5 re f"u8));
        var image = document.Objects.Add(new PdfStream(
            new PdfDictionary
            {
                [PdfNames.Type] = PdfNames.XObject,
                [PdfNames.Subtype] = PdfNames.Image,
                [PdfNames.Width] = PdfInteger.Get(2),
                [PdfNames.Height] = PdfInteger.Get(1),
                [PdfNames.ColorSpace] = PdfNames.DeviceRGB,
                [PdfNames.BitsPerComponent] = PdfInteger.Get(8),
            },
            [255, 0, 0, 0, 128, 255]));
        var form = document.Objects.Add(new PdfStream(
            new PdfDictionary
            {
                [PdfNames.Type] = PdfNames.XObject,
                [PdfNames.Subtype] = PdfNames.Form,
                [PdfName.Create("BBox")] = PdfArray.FromNumbers(0, 0, 200, 200),
                [PdfNames.Group] = new PdfDictionary { [PdfName.Create("S")] = PdfName.Create("Transparency"), [PdfName.Create("CS")] = PdfNames.DeviceRGB },
                [PdfNames.Resources] = new PdfDictionary { [PdfNames.ColorSpace] = colorSpaces },
            },
            "1 0 0 rg 0 0 10 10 re f /CS0 cs 0.5 sc 10 10 10 10 re f"u8));
        var page = document.Pages.Add(new PdfSize(200, 200));
        page.Dictionary[PdfNames.Resources] = new PdfDictionary
        {
            [PdfNames.ColorSpace] = colorSpaces,
            [PdfNames.Pattern] = new PdfDictionary { [PdfName.Create("P1")] = pattern },
            [PdfNames.Shading] = new PdfDictionary { [PdfName.Create("Sh1")] = shading },
            [PdfNames.XObject] = new PdfDictionary { [PdfName.Create("Im1")] = image, [PdfName.Create("Fm1")] = form },
        };
        page.Dictionary[PdfName.Create("Annots")] = new PdfArray(new PdfDictionary
        {
            [PdfNames.Type] = PdfName.Create("Annot"),
            [PdfNames.Subtype] = PdfName.Create("Square"),
            [PdfName.Create("Rect")] = PdfArray.FromNumbers(0, 0, 10, 10),
            [PdfName.Create("C")] = PdfArray.FromNumbers(1, 0, 0),
            [PdfName.Create("IC")] = PdfArray.FromNumbers(0, 0, 0, 1),
        });
        var stream = new PdfStream(new PdfDictionary(), content);
        page.Dictionary[PdfNames.Contents] = document.Objects.Add(stream);
        return document;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetColorConversionSeeds()
    {
        string[] seeds =
        [
            "0.2 0.4 0.6 rg 1 0 0 RG 0 g 10 10 50 50 re B",
            "0 0 0 1 k 0.3 G 10 10 50 50 re B",
            "/CS0 cs 1 sc 10 10 50 50 re f",
            "/CS1 cs 50 20 -30 sc /CS2 CS 1 SC 10 10 50 50 re B",
            "/CS3 cs 1 0 0 /P1 scn 10 10 50 50 re f",
            "/CS4 cs 0.5 0.2 sc 10 10 50 50 re f",
            "/Sh1 sh q 100 0 0 100 0 0 cm /Im1 Do Q /Fm1 Do",
            "q 10 0 0 10 0 0 cm BI /W 1 /H 1 /BPC 8 /CS /RGB ID ÿ\u0000\u0000 EI Q",
            "/DeviceCMYK cs 0 1 0 0 sc /DeviceGray CS 0.5 SC",
        ];
        return seeds.Select((seed, index) => FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"color-conversion-{index}"), seed));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetScanCompressionSeeds()
    {
        // Text: dark lines on light paper; a page with a dark picture; a blank page; noise
        yield return ("scan-text", [40, 20, 240, 240, 30, 240, 240, 240, 30, 30, 240, 240, 240, 240, 240, 240]);
        yield return ("scan-picture", [10, 10, 230, 230, 230, 40, 40, 40, 40, 40, 230, 230]);
        yield return ("scan-blank", [0, 0, 250]);
        yield return ("scan-noise", [63, 63, 1, 200, 17, 99, 250, 3, 140, 66, 12, 230, 180, 7, 90, 210]);
    }
}
