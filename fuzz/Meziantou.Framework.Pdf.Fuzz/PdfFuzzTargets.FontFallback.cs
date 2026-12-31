using System.Buffers;
using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Pdf.Fuzz;

public static partial class PdfFuzzTargets
{
    private static readonly string[] FontFallbackTokens = ["\uFE0F", "\uFE0E", "\u200D", "\u2764", "#", "\U0001F600", "\U0001F44D", "\U0001F3FD", "\U0001F1EB\U0001F1F7", "\u20E3", "\u0628", "\u0644\u0627", "\u0E01", "\u00E9", "e\u0301", " ", "fi", "AV"];

    // The fonts of the fallback lists: Noto Sans, the emoji font of the tests, Noto Naskh Arabic and Helvetica
    private static readonly Lazy<PdfFont[]> FallbackFonts = new(() =>
    [
        LoadFont("NotoSans-Regular.subset.ttf"),
        LoadFont("Noto-COLRv1.subset.ttf"),
        LoadFont("NotoNaskhArabic-Regular.subset.ttf"),
        PdfFont.GetStandardFont(PdfStandardFont.Helvetica),
    ]);

    /// <summary>
    /// The input is an option byte, then a text shown with a font and a list of fallback fonts (both chosen by the option
    /// byte) by <see cref="PdfContentBuilder.ShowText(string, PdfFont, double, IReadOnlyList{PdfFont})"/>. The text is shown
    /// when each of its grapheme clusters has a font of the list that has its characters, and the call throws
    /// <see cref="ArgumentException"/> otherwise. The width measured with the fallback fonts is the width of the text of a
    /// font that has every character, and the page reads back with the text and the width measured.
    /// </summary>
    [FuzzTarget("pdf-font-fallback", MaxLength = 1024)]
    [FuzzSeedSource(nameof(GetFontFallbackSeeds))]
    [FuzzDictionary(nameof(FontFallbackTokens))]
    internal static void FontFallback(byte options, string input)
    {
        var fonts = FallbackFonts.Value;
        var text = input.Length > 200 ? input[..200] : input;
        var font = fonts[options & 3];
        var fallbackFonts = Enumerable.Range(1, (options >> 2) & 3).Select(i => fonts[((options & 3) + i + (options >> 4)) & 3]).ToArray();

        var encodable = true;
        for (var index = 0; index < text.Length;)
        {
            var length = StringInfo.GetNextTextElementLength(text, index);
            var cluster = text.Substring(index, length);
            encodable &= font.CanEncode(cluster) || fallbackFonts.Any(fallback => fallback.CanEncode(cluster));
            index += length;
        }

        double width;
        try
        {
            width = font.GetTextWidth(text, 12, fallbackFonts);
        }
        catch (ArgumentException)
        {
            // A cluster no font has: the text cannot be shown either
            FuzzAssert.False(encodable, "A text whose clusters have a font of the list is not measured");
            try
            {
                new PdfDocument().Pages.Add(new PdfSize(100, 100)).CreateContentBuilder().BeginText().ShowText(text, font, 12, fallbackFonts);
                FuzzAssert.Fail("A text that is not measured is shown");
            }
            catch (ArgumentException)
            {
            }

            return;
        }

        FuzzAssert.True(double.IsFinite(width) && width >= 0, $"The width of the text is {width}");
        if (font.CanEncode(text) && !text.EnumerateRunes().Any(IsVariationSelector))
        {
            FuzzAssert.True(Math.Abs(width - font.GetTextWidth(text, 12)) < 1e-9, "The width with fallback fonts is not the width of the font that has every character");
        }

        var document = new PdfDocument();
        var page = document.Pages.Add(new PdfSize(3000, 100));
        var builder = page.CreateContentBuilder().BeginText().MoveTextPosition(10, 50);
        try
        {
            builder.ShowText(text, font, 12, fallbackFonts);
        }
        catch (ArgumentException)
        {
            FuzzAssert.False(encodable, "A text whose clusters have a font of the list is not shown");
            return;
        }

        FuzzAssert.True(encodable, "A text with a cluster no font of the list has is shown");

        // A mark after the text: it starts where the text ends
        builder.SetFont(PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 12).ShowText("\u00A7").EndText();

        var reopened = PdfDocument.Open(document.ToByteArray(), ReadOptions).Pages[0];
        var mark = reopened.ExtractTextLayout().Lines.SelectMany(line => line.Glyphs).Where(glyph => glyph.Text == "\u00A7").MaxBy(glyph => glyph.Bounds.Left);
        FuzzAssert.True(mark is not null && Math.Abs(mark.Bounds.Left - (10 + width)) < 0.01, $"The text ends at {mark?.Bounds.Left}, its measured width is {width}");
        var extracted = reopened.ExtractText().Replace("\u00A7", "", StringComparison.Ordinal);
        var visible = RemoveInvisible(text.Replace("\u00A7", "", StringComparison.Ordinal));
        var extractedVisible = RemoveInvisible(extracted);

        // The characters of the text, in any order, a bracket as its mirror: the extraction orders the runs of different
        // directions as it reads them. A standard font shows a soft hyphen as a hyphen.
        if (!text.Contains('\u00AD', StringComparison.Ordinal))
        {
            FuzzAssert.Equal(string.Concat(visible.Select(Unmirror).Order()), string.Concat(extractedVisible.Select(Unmirror).Order()), "The text extracted is not the text shown");
        }

        // By code point: some format characters and variation selectors are surrogate pairs
        static string RemoveInvisible(string value)
        {
            var result = new StringBuilder(value.Length);
            for (var index = 0; index < value.Length;)
            {
                var status = Rune.DecodeFromUtf16(value.AsSpan(index), out var rune, out var length);
                if (status is not OperationStatus.Done || !(Rune.IsWhiteSpace(rune) || Rune.IsControl(rune) || Rune.GetUnicodeCategory(rune) is UnicodeCategory.Format || IsVariationSelector(rune)))
                {
                    result.Append(value, index, length);
                }

                index += length;
            }

            return result.ToString();
        }

        static bool IsVariationSelector(Rune rune) => rune.Value is (>= 0xFE00 and <= 0xFE0F) or (>= 0xE0100 and <= 0xE01EF);

        static char Unmirror(char c) => c switch { ')' => '(', ']' => '[', '}' => '{', '>' => '<', '\u00BB' => '\u00AB', '\u203A' => '\u2039', _ => c };
    }

    private static IEnumerable<(string Name, byte[] Data)> GetFontFallbackSeeds()
    {
        // The texts of PdfFontTests: Noto Sans with the emoji font
        yield return FuzzSeed.FromText("emoji", [0x04], "Office \U0001F600 AVATAR");
        yield return FuzzSeed.FromText("variation-sequences", [0x04], "I \u2764\uFE0F #\uFE0F 1");
        yield return FuzzSeed.FromText("text-presentation", [0x04], "a#\uFE0F a# \u2764\uFE0E");
        yield return FuzzSeed.FromText("missing-glyph", [0x04], "\u0E01");
        yield return FuzzSeed.FromText("three-fonts", [0x0C], "Text \U0001F44D\U0001F3FD \u0628\u0644\u0627 \U0001F1EB\U0001F1F7 #\u20E3");
        yield return FuzzSeed.FromText("standard-font", [0x07], "Price: 12 \u20AC \U0001F600");
        yield return FuzzSeed.FromText("no-fallback", [0x00], "Efficient office");
    }
}
