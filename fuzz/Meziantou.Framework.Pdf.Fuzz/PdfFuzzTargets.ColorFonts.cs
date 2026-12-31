using Meziantou.Framework.Fonts;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Rendering;

namespace Meziantou.Framework.Pdf.Fuzz;

public static partial class PdfFuzzTargets
{
    // The glyphs shown of each font: the color glyphs of the fixtures are among the first ones
    private const int ColorFontGlyphCount = 48;

    /// <summary>
    /// The input is an option byte, then a font file: the first glyphs of the font are shown, those of its color tables
    /// (<c>COLR</c>, <c>sbix</c>, <c>CBDT</c>) as Type 3 glyphs unless the option byte is odd. The document is saved the same
    /// way twice, and its page is read back: it has a Type 3 font when the font shows a glyph with its colors, the text
    /// is extracted and the page is rendered.
    /// </summary>
    [FuzzTarget("pdf-color-font-embedding", MaxLength = 32 * 1024)]
    [FuzzSeedSource(nameof(GetColorFontSeeds))]
    internal static void ColorFontEmbedding(byte options, ReadOnlySpan<byte> data)
    {
        PdfFont font;
        try
        {
            font = PdfFont.Load(data, 0, new PdfFontOptions { ColorGlyphs = (options & 1) == 0 ? PdfColorGlyphs.Auto : PdfColorGlyphs.Monochrome });
        }
        catch (Exception ex) when (ex is FontException or UnsupportedPdfFeatureException or ArgumentOutOfRangeException)
        {
            return;
        }

        var face = ((Fonts.EmbeddedPdfFont)font).Face;
        var count = Math.Min(face.GlyphCount, ColorFontGlyphCount);
        var glyphs = new PdfGlyph[count];
        for (var i = 0; i < count; i++)
        {
            glyphs[i] = new PdfGlyph(i, X: i * 20, Y: (i % 3) * 4);
        }

        var hasType3Glyphs = Enumerable.Range(0, count).Any(((Fonts.EmbeddedPdfFont)font).IsType3Glyph);
        FuzzAssert.True(!hasType3Glyphs || font.HasColorGlyphs, "A font without color glyphs shows Type 3 glyphs");
        FuzzAssert.True((options & 1) == 0 || !hasType3Glyphs || face.IsBitmapOnly, "The color glyphs of a monochrome font are Type 3 glyphs");

        var document = new PdfDocument();
        var page = document.Pages.Add(new PdfSize(1000, 100));
        var builder = page.CreateContentBuilder().BeginText().SetFont(font, 16).MoveTextPosition(5, 50);
        if (count > 0)
        {
            builder.ShowGlyphs(glyphs, string.Concat(Enumerable.Repeat("x", count)));
        }

        builder.EndText();

        byte[] bytes;
        try
        {
            bytes = document.ToByteArray();
        }
        catch (InvalidFontException ex) when (ex.Message.Contains("overlap", StringComparison.Ordinal))
        {
            // The subset would be larger than the font
            return;
        }

        FuzzAssert.True(bytes.AsSpan().SequenceEqual(document.ToByteArray()), "Saving the document again gives another file");

        var reopened = PdfDocument.Open(bytes, ReadOptions).Pages[0];
        var fonts = reopened.Resources?.Get<PdfDictionary>(PdfNames.Font);
        var type3Count = fonts?.Keys.Count(key => fonts.Get<PdfDictionary>(key)?.GetName(PdfNames.Subtype)?.Value == "Type3") ?? 0;
        FuzzAssert.Equal(hasType3Glyphs || face.IsBitmapOnly, type3Count > 0, "The Type 3 fonts are not those of the color glyphs");

        foreach (var type3 in fonts?.Keys.Select(key => fonts.Get<PdfDictionary>(key)!).Where(value => value.GetName(PdfNames.Subtype)?.Value == "Type3") ?? [])
        {
            var box = type3.Get<PdfArray>(PdfNames.FontBBox)!;
            FuzzAssert.True(box.GetNumber(0) <= box.GetNumber(2) && box.GetNumber(1) <= box.GetNumber(3), "The box of a Type 3 font is reversed");
        }

        // The glyphs do not show the characters of the text: it is their replacement text
        var text = reopened.ExtractText();
        FuzzAssert.True(text.All(c => c == 'x' || char.IsWhiteSpace(c)), $"The text extracted is not the text shown: '{text}'");

        using var image = reopened.Render(new PdfRenderOptions { Dpi = 18 });
        FuzzAssert.Equal(250, image.Width, "The page is not rendered at its size");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetColorFontSeeds()
    {
        foreach (var name in typeof(PdfFuzzTargets).Assembly.GetManifestResourceNames().Where(name => name.StartsWith("color-fonts/", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var stream = typeof(PdfFuzzTargets).Assembly.GetManifestResourceStream(name)!;
            using var data = new MemoryStream();
            stream.CopyTo(data);
            var font = data.ToArray();
            var seedName = Path.GetFileNameWithoutExtension(name["color-fonts/".Length..]);
            yield return (seedName, [0, .. font]);
            yield return (seedName + "-monochrome", [1, .. font]);
            if (seedName == "color-bitmaps")
            {
                // The font without its outlines: every glyph is a Type 3 glyph
                var tableCount = (font[4] << 8) | font[5];
                for (var record = 12; record < 12 + (tableCount * 16); record += 16)
                {
                    if (font.AsSpan(record, 4).SequenceEqual("glyf"u8) || font.AsSpan(record, 4).SequenceEqual("loca"u8))
                    {
                        font[record + 3] = (byte)'X';
                    }
                }

                yield return ("bitmap-only", [0, .. font]);
            }
        }
    }
}
