using System.Globalization;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Rendering;

namespace Meziantou.Framework.Pdf.Fuzz;

/// <summary>
/// The changes of the content, checked with what the page shows: a redacted page shows nothing in the area, and nothing it
/// did not show before.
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
