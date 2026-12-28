using System.Globalization;
using System.Text.RegularExpressions;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Rendering.Fonts;
using Meziantou.Framework.Pdf.Text;

namespace Meziantou.Framework.Pdf.Tests;

public sealed class PdfTextExtractionTests
{
    [Theory]
    [InlineData("BT /F1 12 Tf 72 720 Td (Hello) Tj ET", "Hello")]
    [InlineData("BT /F1 12 Tf 72 720 Td [(Hel) 0 (lo)] TJ ET", "Hello")]
    [InlineData("BT /F1 12 Tf 72 720 Td [(Hello) -2000 (World)] TJ ET", "Hello World")]
    [InlineData("BT /F1 12 Tf 72 720 Td (Hello) Tj 0 -14 Td (World) Tj ET", "Hello\nWorld")]
    [InlineData("BT /F1 12 Tf 14 TL 72 720 Td (Hello) Tj T* (World) Tj ET", "Hello\nWorld")]
    [InlineData("BT /F1 12 Tf 14 TL 72 720 Td (Hello) Tj (World) ' ET", "Hello\nWorld")]
    [InlineData("BT /F1 12 Tf 72 720 Td (Hello) Tj ET BT /F1 12 Tf 200 720 Td (World) Tj ET", "Hello World")]
    [InlineData("BT /F1 12 Tf 72 720 Td (A) Tj ET BT /F1 12 Tf 72 100 Td (B) Tj ET", "A\nB")]
    [InlineData("2 0 0 2 0 0 cm BT /F1 6 Tf 36 360 Td (Hello) Tj ( World) Tj ET", "Hello World")]
    [InlineData("BT /F1 12 Tf 0 1 -1 0 300 300 Tm (Up) Tj ET", "Up")]
    [InlineData("BT /F1 12 Tf 72 720 Td (\\(\\)\\\\) Tj ET", "()\\")]
    [InlineData("BT /F2 12 Tf 72 720 Td (abg) Tj ET", "\u03B1\u03B2\u03B3")]
    [InlineData("BT /F3 12 Tf 72 720 Td (\\001\\002) Tj ET", "\uFB01\u00E9")]
    [InlineData("BT /F4 12 Tf 72 720 Td <00410042> Tj ET", "AB")]
    [InlineData("BT /F4 12 Tf 72 720 Td <0001> Tj ET", "\u4E2D\u6587")]
    [InlineData("q BT /F1 12 Tf 72 720 Td (In) Tj ET Q BT /F1 12 Tf 72 700 Td (Out) Tj ET", "In\nOut")]
    [InlineData("BT /F1 12 Tf 72 720 Td (No font) Tj /Missing 12 Tf (x) Tj ET", "No font")]
    [InlineData("/Form Do", "In a form")]
    [InlineData("BI /W 1 /H 1 /CS /G /BPC 8 ID \u00FF EI BT /F1 12 Tf 72 720 Td (After image) Tj ET", "After image")]
    [InlineData("BT /F1 12 Tf 72 720 Td [(A) [(B)] (C)] TJ ET", "AC")]
    [InlineData("BT /F1 12 Tf 72 720 Td [(A) foo true null /N (B)] TJ ET", "AB")]
    [InlineData("BT /F1 12 Tf 72 720 Td [<41> -2000 <4243>] TJ ET", "A BC")]
    [InlineData("BT /F1 12 Tf 72 720 Td [(A) ) >> { } << /K 1 >> (B)] TJ ET", "AB")]
    [InlineData("BT /F1 12 Tf 72 720 Td (Before) Tj [(A) (B) ET", "Before")]
    [InlineData("BT /F1 12 Tf 72 720 Td [(A) endobj (B)] TJ (C) Tj ET", "C")]
    [InlineData("BT /F1 12 Tf 72 720 Td (A) (B) Tj ET", "B")]
    [InlineData("BT /F#31 12 Tf 72 720 Td (Escaped) Tj ET", "Escaped")]
    [InlineData("BT /F1 12 Tf 14 TL 72 720 Td (Hello) Tj 1 2 (World) \" ET", "Hello\nWorld")]
    [InlineData("BT /F1 12 Tf 72 720 Td (\\101\\102\\\r\nC) Tj ET", "ABC")]
    [InlineData("BT /F1 12 Tf 72 720 Td true Tc (A) Tj null 0 Td (B) Tj ET", "AB")]
    [InlineData("BT /F1 true Tf 72 720 Td (A) Tj ET", "A")]
    public void Extract(string content, string expected)
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R /F2 6 0 R /F3 7 0 R /F4 8 0 R >> /XObject << /Form 11 0 R >> >> /Contents 5 0 R >>")
            .Add(4, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>")
            .Add(5, HandWrittenPdf.Stream(content))
            .Add(6, "<< /Type /Font /Subtype /Type1 /BaseFont /Symbol >>")
            .Add(7, "<< /Type /Font /Subtype /Type1 /BaseFont /Times-Roman /Encoding << /Differences [1 /fi /eacute] >> >>")
            .Add(8, "<< /Type /Font /Subtype /Type0 /BaseFont /Custom /Encoding /Identity-H /DescendantFonts [9 0 R] /ToUnicode 10 0 R >>")
            .Add(9, "<< /Type /Font /Subtype /CIDFontType2 /BaseFont /Custom /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /DW 1000 >>")
            .Add(10, HandWrittenPdf.Stream("/CIDInit /ProcSet findresource begin 12 dict begin begincmap 1 begincodespacerange <0000> <FFFF> endcodespacerange 2 beginbfchar <0041> <0041> <0001> <4E2D6587> endbfchar 1 beginbfrange <0042> <0043> <0042> endbfrange endcmap end end"))
            .Add(11, HandWrittenPdf.Stream("BT /F1 10 Tf 0 0 Td (In a form) Tj ET", " /Type /XObject /Subtype /Form /BBox [0 0 100 100]"));

        var document = PdfDocument.Open(file.ToArray());

        Assert.Equal(expected, document.Pages[0].ExtractText());
    }

    private static HandWrittenPdf CreateWithGraphicsStates(string content)
    {
        // The font 6 shows an omega for the code of A, twice as wide
        return new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> /ExtGState << /G1 << /Font [4 0 R 12] >> /G2 << /Font [6 0 R 20] >> /G3 << /Font [6 0 R] >> /G4 << /Font 6 0 R >> /G5 << /Font [6 0 R /X] >> /G6 << /Font [7 0 R 20] >> /G7 << /LW 2 >> /G8 << /Font [6 0 R 20 0] >> >> >> /Contents 5 0 R >>")
            .Add(4, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>")
            .Add(5, HandWrittenPdf.Stream(content))
            .Add(6, "<< /Type /Font /Subtype /Type1 /BaseFont /Custom /FirstChar 65 /Widths [1334] /Encoding << /Differences [65 /Omega] >> >>");
    }

    [Theory]
    [InlineData("BT /G1 gs 50 600 Td (Hello) Tj ET", "Hello")]
    [InlineData("BT /F1 12 Tf /G2 gs 50 600 Td (A) Tj ET", "\u2126")]
    [InlineData("BT /F1 12 Tf /G8 gs 50 600 Td (A) Tj ET", "\u2126")]
    [InlineData("BT /G2 gs /F1 12 Tf 50 600 Td (A) Tj ET", "A")]
    [InlineData("/G1 gs q /G2 gs BT 50 600 Td (A) Tj ET Q BT 50 580 Td (A) Tj ET", "\u2126\nA")]
    [InlineData("BT /F1 12 Tf /G3 gs /G4 gs /G5 gs /G6 gs /G7 gs /Missing gs 50 600 Td (A) Tj ET", "A")] // Damaged entries, and other parameters
    public void TheFontOfAGraphicsStateIsUsed(string content, string expected)
    {
        var page = PdfDocument.Open(CreateWithGraphicsStates(content).ToArray()).Pages[0];

        Assert.Equal(expected, page.ExtractText());
    }

    [Fact]
    public void TheFontOfAGraphicsStateIsUsedByTheSearchTheRedactionAndTheEdition()
    {
        // The omega and the letter after it have the widths and the size of the font of the graphics state
        const string Content = "BT /F1 12 Tf 50 600 Td (Keep ) Tj /G2 gs (A) Tj /G1 gs (secret text) Tj ET";
        var data = CreateWithGraphicsStates(Content).ToArray();
        var glyphs = PdfDocument.Open(data).Pages[0].ExtractTextLayout().Lines.Single().Glyphs;
        Assert.Equal(20, glyphs[5].FontSize);
        Assert.Equal(26.68, glyphs[5].Bounds.Width, 6);
        Assert.Equal(12, glyphs[6].FontSize);
        Assert.Equal(glyphs[5].End, glyphs[6].Origin);

        var redacted = PdfDocument.Open(data);
        Assert.Equal(1, redacted.RedactText("secret").MatchCount);
        Assert.Equal("Keep \u2126 text", PdfDocument.Open(redacted.ToByteArray()).Pages[0].ExtractText());

        // The omega is not an A: the redaction and the search agree on its font
        Assert.Equal(0, PdfDocument.Open(data).RedactText("A").MatchCount);
        Assert.Equal(1, redacted.RedactText("\u2126").MatchCount);
        Assert.Equal("Keep text", string.Join(' ', PdfDocument.Open(redacted.ToByteArray()).Pages[0].ExtractText().Split(' ', StringSplitOptions.RemoveEmptyEntries)));

        var replaced = PdfDocument.Open(data);
        Assert.Equal(1, replaced.ReplaceText("secret", "public").ReplacedCount);
        Assert.Equal("Keep \u2126public text", PdfDocument.Open(replaced.ToByteArray()).Pages[0].ExtractText());
    }

    private static PdfPage OpenWithFont(string content, string font)
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>")
            .Add(4, "<< /Type /Font " + font + " >>")
            .Add(5, HandWrittenPdf.Stream(content));
        return PdfDocument.Open(file.ToArray()).Pages[0];
    }

    [Theory]
    [InlineData("/Subtype /TrueType /BaseFont /Arial /Encoding /MacRomanEncoding", "<41AD42B243B344B045>", "A\u2260B\u2264C\u2265D\u221EE")]
    [InlineData("/Subtype /TrueType /BaseFont /Arial /Encoding /MacRomanEncoding", "<B6B7B8B9BABDC3C5C6D7F0>", "\u2202\u2211\u220F\u03C0\u222B\u2126\u221A\u2248\u2206\u25CA\uF8FF")]
    [InlineData("/Subtype /TrueType /BaseFont /Arial /Encoding << /BaseEncoding /MacRomanEncoding >>", "<41AD42>", "A\u2260B")]
    [InlineData("/Subtype /TrueType /BaseFont /Arial /Encoding /MacRomanEncoding", "<DB>", "\u00A4")] // The euro sign of Mac OS is not in MacRomanEncoding
    [InlineData("/Subtype /Type1 /BaseFont /Helvetica /Encoding /MacRomanEncoding", "<41AD42B243B344B045>", "A B C D E")] // The undefined codes are as wide as a space
    [InlineData("/Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding", "<7F818D8F909D95>", "\u2022\u2022\u2022\u2022\u2022\u2022\u2022")]
    [InlineData("/Subtype /Type1 /BaseFont /Custom /Encoding /MacExpertEncoding", "<475748492F>", "\u00BC\uFB01\u00BD\u00BE\u2044")]
    public void NamedEncodings(string font, string codes, string expected) => Assert.Equal(expected, OpenWithFont("BT /F1 12 Tf 50 700 Td [" + string.Concat(codes.Trim('<', '>').Chunk(2).Select(code => "<" + new string(code) + ">")) + "] TJ ET", font).ExtractText());

    [Theory]
    [InlineData("BT 40 Tc /F1 12 Tf 1 0 0 1 50 700 Tm (M) Tj 1 0 0 1 60 700 Tm (o) Tj 1 0 0 1 66.7 700 Tm (d) Tj ET", "Mod")]
    [InlineData("BT 4 Tc /F1 12 Tf 1 0 0 1 50 700 Tm (M) Tj 1 0 0 1 60 700 Tm (o) Tj 1 0 0 1 68.6 700 Tm (d) Tj ET", "Mo d")] // The spacing hides the gap between the words
    [InlineData("BT 40 Tw /F1 12 Tf 1 0 0 1 50 700 Tm (a ) Tj 1 0 0 1 60 700 Tm (b) Tj ET", "a b")]
    [InlineData("BT /F1 12 Tf 50 700 Td 10 Tc (abc) Tj ET", "abc")]
    [InlineData("BT /F1 12 Tf 50 700 Td 10 Tc [(a) 50 (b) -50 (c)] TJ (d) Tj ET", "abcd")]
    [InlineData("BT /F1 12 Tf 50 700 Td 10 Tc [(ab) -1000 (c)] TJ ET", "ab c")]
    [InlineData("BT /F1 10 Tf 10 Tc 1 0 0 1 50 700 Tm (a) Tj 1 0 0 1 65.56 700 Tm (b) Tj ET", "ab")] // Placed where the spacing moves it
    [InlineData("BT /F1 12 Tf 50 Tz 50 700 Td [(two) -280 (words)] TJ ET", "two words")]
    [InlineData("BT /F1 12 Tf 50 Tz 50 700 Td [(two) -100 (words)] TJ ET", "twowords")]
    [InlineData("BT /F1 1 Tf 6 0 0 12 50 700 Tm [(two) -280 (words)] TJ ET", "two words")]
    [InlineData("BT /F1 1 Tf 12 0 0 6 50 700 Tm [(two) -100 (words)] TJ ET", "two words")] // Text wider than its font: the threshold follows the height, as before
    [InlineData("BT /F1 -12 Tf -1 0 0 -1 50 700 Tm [(Hello) -500 (world)] TJ ET", "Hello world")]
    [InlineData("BT /F1 -12 Tf -1 0 0 -1 50 700 Tm [(Hello) -5000 (world)] TJ ET", "Hello world")]
    public void SpacesAreTheGapsOnThePage(string content, string expected)
    {
        var page = OpenWithHelvetica(content);

        Assert.Equal(expected, page.ExtractText());
        Assert.Equal(expected, page.ExtractTextLayout().Text);
        Assert.Equal(expected, page.ExtractText(new PdfTextExtractionOptions { ReadingOrder = PdfTextReadingOrder.Layout }));
    }

    [Theory]
    [InlineData("/F1 -12 Tf -1 0 0 -1 50 700 Tm", 0)]
    [InlineData("/F1 -12 Tf 1 0 0 1 50 700 Tm", 180)]
    [InlineData("/F1 12 Tf -100 Tz 1 0 0 1 50 700 Tm", 180)]
    [InlineData("/F1 12 Tf -1 0 0 -1 50 700 Tm", 180)]
    [InlineData("/F1 -12 Tf 0 -1 1 0 50 700 Tm", 90)]
    [InlineData("/F1 12 Tf 1 0 0 1 50 700 Tm", 0)]
    public void TheAngleIsTheDirectionOfTheWriting(string operators, double expected)
    {
        var glyphs = ExtractWithHelvetica("BT " + operators + " (ab) Tj ET").Lines.Single().Glyphs;

        var angle = Math.Atan2(glyphs[1].Origin.Y - glyphs[0].Origin.Y, glyphs[1].Origin.X - glyphs[0].Origin.X) * 180 / Math.PI;
        Assert.Equal(expected, Math.Abs(angle), 6);
        Assert.All(glyphs, glyph => Assert.Equal(expected, glyph.Angle, 6));
        Assert.All(glyphs, glyph => Assert.Equal(12, glyph.FontSize, 6));
    }

    [Theory]
    [InlineData("/FontMatrix [1 0 0 1 0 0] /FontBBox [0 -2 5 6]", 8, 698, 706)]
    [InlineData("/FontMatrix [1 0 0 -1 0 0] /FontBBox [0 -6 5 2]", 8, 698, 706)]
    [InlineData("/FontMatrix [1 0 0 1 0 0] /FontBBox [0 0 0 0]", 5, 699, 704)] // No box: the width of the widest glyph
    [InlineData("/FontMatrix [1 0 0 1 0 0]", 5, 699, 704)]
    public void Type3FontsDrawnInAnotherSizeThanTheFontSize(string entries, double fontSize, double bottom, double top)
    {
        var font = "/Subtype /Type3 " + entries + " /CharProcs << >> /Encoding << /Differences [97 /a /b /c /d] >> /FirstChar 97 /LastChar 100 /Widths [5 5 5 5]";
        var page = OpenWithFont("BT /F1 1 Tf 1 0 0 1 50 700 Tm (a) Tj 1 0 0 1 55.3 700 Tm (b) Tj 1 0 0 1 60.6 700 Tm (c) Tj 1 0 0 1 65.6 701 Tm (d) Tj 1 0 0 1 73 701 Tm (a) Tj ET", font);

        Assert.Equal("abcd a", page.ExtractText());
        var glyph = page.ExtractTextLayout().Lines.Single().Glyphs[0];
        Assert.Equal(fontSize, glyph.FontSize, 6);
        Assert.Equal(new PdfRectangle(50, bottom, 55, top), Round(glyph.Bounds));

        // The replacement finds the glyphs of the match by their size
        var match = Assert.Single(page.FindText("abc"));
        Assert.Equal(1, page.ReplaceText([match], "b").ReplacedCount);
    }

    [Theory]
    [InlineData("/FontMatrix [0.001 0 0 0.001 0 0] /FontBBox [0 0 5 5] /Widths [500]", 5)]
    [InlineData("/FontMatrix [0.012 0 0 0.012 0 0] /FontBBox [0 -20 70 60] /Widths [41.7]", 5.004)] // A bitmap font of 83 pixels per em
    [InlineData("/FontMatrix [0.012 0 0 0.012 0 0] /FontBBox [0 0 30 30] /Widths [41.7]", 5.004)]
    public void Type3FontsDrawnAtTheFontSize(string entries, double width)
    {
        var page = OpenWithFont("BT /F1 10 Tf 50 700 Td (a) Tj ET", "/Subtype /Type3 " + entries + " /CharProcs << >> /Encoding << /Differences [97 /a] >> /FirstChar 97 /LastChar 97");

        var glyph = page.ExtractTextLayout().Lines.Single().Glyphs.Single();

        Assert.Equal(10, glyph.FontSize);
        Assert.Equal(new PdfRectangle(50, 698, 50 + width, 708), Round(glyph.Bounds));
    }

    [Fact]
    public void PagesOfDifferentSizesAreExtractedAsByThemselves()
    {
        // The extraction of a page reserves the glyphs of the largest page extracted before it
        var document = new PdfDocument();
        var font = PdfFont.GetStandardFont(PdfStandardFont.Helvetica);
        foreach (var lineCount in new[] { 60, 1, 0, 30 })
        {
            var builder = document.Pages.Add(PdfSize.A4).CreateContentBuilder();
            for (var line = 0; line < lineCount; line++)
            {
                builder.DrawText($"Line {line} of a page of {lineCount} lines with some words", font, 9, 40, 800 - (line * 11));
            }
        }

        using var stream = new MemoryStream();
        document.Save(stream);
        var data = stream.ToArray();

        var shared = PdfDocument.Open(data);
        foreach (var index in new[] { 0, 1, 2, 3, 0, 1 })
        {
            var page = PdfDocument.Open(data).Pages[index];
            Assert.Equal(page.ExtractText(), shared.Pages[index].ExtractText());

            var expected = page.ExtractTextLayout();
            var actual = shared.Pages[index].ExtractTextLayout();
            Assert.Equal(expected.Text, actual.Text);
            Assert.Equal(expected.Lines.Count, actual.Lines.Count);
            for (var line = 0; line < expected.Lines.Count; line++)
            {
                Assert.Equal(expected.Lines[line].Text, actual.Lines[line].Text);
                Assert.Equal(expected.Lines[line].Bounds, actual.Lines[line].Bounds);
                Assert.Equal(
                    expected.Lines[line].Glyphs.Select(glyph => (glyph.Text, glyph.Origin, glyph.End, glyph.Bounds)),
                    actual.Lines[line].Glyphs.Select(glyph => (glyph.Text, glyph.Origin, glyph.End, glyph.Bounds)));
            }
        }

        Assert.StartsWith("Line 0 of a page of 60 lines", shared.Pages[0].ExtractText(), StringComparison.Ordinal);
        Assert.Equal(60, shared.Pages[0].ExtractTextLayout().Lines.Count);
        Assert.Equal("Line 0 of a page of 1 lines with some words", shared.Pages[1].ExtractText());
        Assert.Equal("", shared.Pages[2].ExtractText());
        Assert.Empty(shared.Pages[2].ExtractTextLayout().Lines);
    }

    [Fact]
    public void RecursiveFormsStop()
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Resources 4 0 R /Contents 5 0 R >>")
            .Add(4, "<< /XObject << /X 5 0 R >> >>")
            .Add(5, HandWrittenPdf.Stream("/X Do", " /Type /XObject /Subtype /Form /Resources 4 0 R"));

        Assert.Equal("", PdfDocument.Open(file.ToArray()).Pages[0].ExtractText());
    }

    [Fact]
    public void FormsThatPaintFormsSeveralTimesAreBounded()
    {
        // Each form paints the next one twice: the work doubles at each of the 16 levels
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Resources 4 0 R /Contents 10 0 R >>")
            .Add(4, "<< /Font << /F1 5 0 R >> /XObject << " + string.Concat(Enumerable.Range(0, 20).Select(i => $"/X{i} {10 + i} 0 R ")) + ">> >>")
            .Add(5, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
        for (var i = 0; i < 20; i++)
        {
            var content = (i < 19 ? $"/X{i + 1} Do /X{i + 1} Do " : "") + "BT /F1 1 Tf (" + new string('x', 5000) + ") Tj ET";
            file.Add(10 + i, HandWrittenPdf.Stream(content, " /Type /XObject /Subtype /Form /Resources 4 0 R"));
        }

        var document = PdfDocument.Open(file.ToArray());

        Assert.Throws<PdfResourceLimitException>(() => document.Pages[0].ExtractText());
    }

    [Fact]
    public void GlyphsKeptInMemoryAreBounded()
    {
        // Few operators but many glyphs: the glyphs have a limit of their own
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Resources 4 0 R /Contents 10 0 R >>")
            .Add(4, "<< /Font << /F1 5 0 R >> /XObject << " + string.Concat(Enumerable.Range(0, 20).Select(i => $"/X{i} {10 + i} 0 R ")) + ">> >>")
            .Add(5, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
        for (var i = 0; i < 20; i++)
        {
            var content = (i < 19 ? $"/X{i + 1} Do /X{i + 1} Do " : "") + "BT /F1 1 Tf (" + new string('x', 100) + ") Tj ET";
            file.Add(10 + i, HandWrittenPdf.Stream(content, " /Type /XObject /Subtype /Form /Resources 4 0 R"));
        }

        var document = PdfDocument.Open(file.ToArray());

        var exception = Assert.Throws<PdfResourceLimitException>(() => document.Pages[0].ExtractText());
        Assert.Contains("shows more than", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ReplacementTextsPaintedManyTimesAreBounded()
    {
        // Each form paints the next one twice, and each has a long replacement text in its resources
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Resources 4 0 R /Contents 10 0 R >>")
            .Add(4, "<< /Properties << /P0 << /ActualText (" + new string('x', 100_000) + ") >> >> /XObject << " + string.Concat(Enumerable.Range(0, 20).Select(i => $"/X{i} {10 + i} 0 R ")) + ">> >>");
        for (var i = 0; i < 20; i++)
        {
            var content = (i < 19 ? $"/X{i + 1} Do /X{i + 1} Do " : "") + "/Span /P0 BDC EMC";
            file.Add(10 + i, HandWrittenPdf.Stream(content, " /Type /XObject /Subtype /Form /Resources 4 0 R"));
        }

        var document = PdfDocument.Open(file.ToArray());

        var exception = Assert.Throws<PdfResourceLimitException>(() => document.Pages[0].ExtractText());
        Assert.Contains("characters", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CMapWithManyRangesIsBounded()
    {
        var ranges = string.Concat(Enumerable.Range(0, 100_000).Select(i => $"<{i:X4}> <{i:X4}> "));
        var toUnicode = "1 begincodespacerange " + ranges + "endcodespacerange 1 beginbfrange " + string.Concat(Enumerable.Range(0, 100_000).Select(i => $"<{i:X4}> <{i:X4}> <0041> ")) + "endbfrange";
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>")
            .Add(4, "<< /Type /Font /Subtype /Type0 /BaseFont /X /Encoding /Identity-H /DescendantFonts [<< /Type /Font /Subtype /CIDFontType2 /BaseFont /X /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> >>] /ToUnicode 6 0 R >>")
            .Add(5, HandWrittenPdf.Stream("BT /F1 12 Tf <0000 0001 FFFF> Tj ET"))
            .Add(6, HandWrittenPdf.Stream(toUnicode));

        var document = PdfDocument.Open(file.ToArray());

        Assert.Equal("AA", document.Pages[0].ExtractText());
    }

    [Fact]
    public void TextWrittenByTheBuilder()
    {
        var document = new PdfDocument();
        var font = PdfFont.GetStandardFont(PdfStandardFont.TimesRoman);
        document.Pages.Add(PdfSize.A4).CreateContentBuilder()
            .BeginText()
            .SetFont(font, 11)
            .MoveTextPosition(50, 800)
            .ShowText("Caf\u00E9 \u2014 \u20AC5")
            .ShowText(["Ke", 80, "rning"])
            .EndText()
            .DrawText("\u03C0 \u2248 3.14", PdfFont.GetStandardFont(PdfStandardFont.Symbol), 11, 50, 780);

        var text = PdfDocument.Open(document.ToByteArray()).Pages[0].ExtractText();

        Assert.Equal("Caf\u00E9 \u2014 \u20AC5Kerning\n\u03C0 \u2248 3.14", text);
    }

    [Fact]
    public void CodesOfDifferentLengthsWithTheSameValueAreDistinct()
    {
        // <41> and <0041> are two codes of a mixed-length code space: each has its own text and its own CID
        var encoding = "begincmap 2 begincodespacerange <41> <41> <0000> <00FF> endcodespacerange 2 begincidchar <41> 1 <0041> 2 endcidchar endcmap";
        var toUnicode = "begincmap 2 begincodespacerange <41> <41> <0000> <00FF> endcodespacerange 2 beginbfchar <41> <0058> <0041> <0059> endbfchar endcmap";
        var document = OpenComposite("BT /F1 10 Tf 72 720 Td <41004141> Tj ET", "/Encoding 6 0 R", "/W [1 [500] 2 [1000]]", (6, HandWrittenPdf.Stream(encoding)), (7, HandWrittenPdf.Stream(toUnicode)));

        Assert.Equal("XYX", document.Pages[0].ExtractText());
        var glyphs = document.Pages[0].ExtractTextLayout().Lines.Single().Glyphs;
        Assert.Equal([72, 77, 87], glyphs.Select(glyph => Math.Round(glyph.Origin.X, 6, MidpointRounding.AwayFromZero)));

        var font = document.Pages[0].Resources!.Get<PdfDictionary>(PdfNames.Font)!.Get<PdfDictionary>(PdfName.Create("F1"))!;
        var decoder = (CompositeFontDecoder)PdfFontDecoder.Create(font, new DerivedObjectCache());
        var (shortCode, shortLength) = decoder.ReadCode([0x41]);
        var (longCode, longLength) = decoder.ReadCode([0x00, 0x41]);
        Assert.Equal((1, 2), (shortLength, longLength));
        Assert.Equal((1, 2), (decoder.GetCid(shortCode), decoder.GetCid(longCode)));
    }

    [Fact]
    public void CMapCodeSpacesMatchEachByte()
    {
        // GB 18030: <8130> is not a two-byte code (its second byte is below 0x40), it starts a four-byte code
        var document = OpenComposite("BT /F1 10 Tf 72 720 Td <4181308130D6D0> Tj ET", "/Encoding /GBK2K-H");

        Assert.Equal("A\u0080\u4E2D", document.Pages[0].ExtractText());
    }

    [Fact]
    public void WideRangeBeforeManyOverlappingRanges()
    {
        // The wide range contains the code; the ten ranges after it start before the code and do not contain it
        var ranges = "<0000> <00FF> <0041> " + string.Concat(Enumerable.Range(0, 10).Select(i => $"<{0x10 + i:X4}> <{0x10 + i:X4}> <0061> "));
        var document = OpenComposite("BT /F1 10 Tf 72 720 Td <00F0 0012 0030> Tj ET", toUnicode: "begincmap 1 begincodespacerange <0000> <FFFF> endcodespacerange 11 beginbfrange " + ranges + "endbfrange endcmap");

        Assert.Equal("\u0131aq", document.Pages[0].ExtractText());
    }

    [Fact]
    public void LaterMappingsReplaceEarlierOnes()
    {
        var toUnicode = "begincmap 1 begincodespacerange <0000> <FFFF> endcodespacerange 1 beginbfchar <0020> <0051> endbfchar 2 beginbfrange <0000> <00FF> <0041> <0010> <0010> <007A> endbfrange 1 beginbfchar <0030> <0052> endbfchar endcmap";
        var document = OpenComposite("BT /F1 10 Tf 72 720 Td <0010 0020 0030 0011> Tj ET", toUnicode: toUnicode);

        Assert.Equal("zaRR", document.Pages[0].ExtractText());
    }

    [Theory]
    [InlineData("<0001> <0003> <D835DC00>", "<000100020003>", "\U0001D400\U0001D401\U0001D402")]
    [InlineData("<0010> <0011> <D83DDFFF>", "<00100011>", "\U0001F7FF\U0001F800")]
    [InlineData("<0020> <0022> <0041D7FE>", "<002000210022>", "A\uD7FEA\uD7FF")]
    [InlineData("<0030> <0031> <DBFFDFFF>", "<00300031>", "\U0010FFFF")]
    public void UnicodeRangesWithSupplementaryCharacters(string range, string codes, string expected)
    {
        var document = OpenComposite($"BT /F1 10 Tf 72 720 Td {codes} Tj ET", toUnicode: "begincmap 1 begincodespacerange <0000> <FFFF> endcodespacerange 1 beginbfrange " + range + " endbfrange endcmap");

        Assert.Equal(expected, document.Pages[0].ExtractText());
    }

    [Fact]
    public void LongDestinationsOfRangesAreBounded()
    {
        // Each code of the range would have its own copy of the destination: 65,536 times 100,000 characters
        var destination = string.Concat(Enumerable.Repeat("0041", 100_000));
        var toUnicode = "begincmap 1 begincodespacerange <0000> <FFFF> endcodespacerange 1 beginbfrange <0000> <FFFF> <" + destination + "> endbfrange endcmap";

        var replaced = OpenComposite("BT /F1 10 Tf 72 720 Td <0001> Tj ET", toUnicode: toUnicode);
        var infinite = OpenComposite("BT /F1 10 Tf 1e308 0 0 1 1e308 0 Tm <" + string.Concat(Enumerable.Range(1, 4000).Select(code => code.ToString("X4", CultureInfo.InvariantCulture))) + "> Tj ET", toUnicode: toUnicode);
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        replaced.ReplaceText("A", "B");
        var text = infinite.Pages[0].ExtractText();
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;

        Assert.Equal("", text);
        Assert.True(allocated < 100_000_000, $"{allocated} bytes allocated");

        // The first code of the range is the destination itself, whatever its length
        Assert.HasCount(100_000, OpenComposite("BT /F1 10 Tf 72 720 Td <0000> Tj ET", toUnicode: toUnicode).Pages[0].ExtractText());
    }

    [Fact]
    public void RangeDestinationsOf512BytesAreKept()
    {
        var start = new string('a', 255);

        Assert.Equal(start + "c", CMap.GetRangeText(start + "a", 2));
        Assert.Null(CMap.GetRangeText(start + "aa", 2));
    }

    [Theory]
    [InlineData("A", 1u, "B")]
    [InlineData("\uD7FF", 1u, null)]
    [InlineData("\uDBFF\uDFFF", 1u, null)]
    [InlineData("\uFFFE", 1u, "\uFFFF")]
    [InlineData("\uFFFF", 1u, null)]
    [InlineData("", 1u, null)]
    public void UnicodeRangeIncrement(string start, uint offset, string? expected) => Assert.Equal(expected, CMap.GetRangeText(start, offset));

    [Theory]
    [InlineData("/D [1 0 ID \u00FF EI ")]
    [InlineData("/D [[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[ ID \u00FF EI ")]
    [InlineData("/D << /A ID \u00FF EI ")]
    [InlineData("/W ID \u00FF EI ")]
    public void MalformedInlineImageDictionaryKeepsTheText(string image)
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>")
            .Add(4, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")
            .Add(5, HandWrittenPdf.Stream("BT /F1 12 Tf 72 720 Td (Before) Tj ET BI " + image + "BT /F1 12 Tf 72 700 Td (After) Tj ET"));

        Assert.Equal("Before\nAfter", PdfDocument.Open(file.ToArray()).Pages[0].ExtractText());
    }

    [Theory]
    [InlineData("BI ", "/K [ ", " ID x EI ")]
    [InlineData("BI ", "/K << ", " ID x EI ")]
    [InlineData("", "BI /K [ /K [ ID x EI ", "")]
    [InlineData("", "BI /K [ ", "")]
    public void TheValuesOfAnInlineImageThatAreNotClosedAreNotParsedAgainForEachKey(string start, string repeated, string end)
    {
        // Each value reads the ones after it, up to the maximum depth: with a new attempt for each key, the arrays of the
        // failed attempts alone take gigabytes
        var content = Encoding.Latin1.GetBytes(start + string.Concat(Enumerable.Repeat(repeated, 40_000)) + end + "BT /F1 12 Tf (After) Tj ET");
        var reader = new Content.ContentStreamReader(content, maxDepth: 256);
        var operations = 0;
        var before = GC.GetAllocatedBytesForCurrentThread();

        while (reader.TryRead(out _))
        {
            operations++;
        }

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < 100_000_000, $"{allocated} bytes allocated");
        Assert.True(operations > 0);
    }

    [Fact]
    public void VerticalMetricsOfTheCIDFont()
    {
        // DW2: displacement -500; W2: CID 3 moves by -2000. Tc is added to the vertical displacement (9.4.4)
        var document = OpenComposite("BT /F1 10 Tf 100 700 Td <0001000200030001> Tj 1 Tc <0001 0001> Tj ET", "/Encoding /Identity-V", "/DW2 [880 -500] /W2 [3 [-2000 250 880]]", toUnicode: "begincmap 1 begincodespacerange <0000> <FFFF> endcodespacerange 1 beginbfrange <0001> <0003> <0041> endbfrange endcmap");

        var layout = document.Pages[0].ExtractTextLayout();

        Assert.Equal("ABCAAA", layout.Text);
        var glyphs = layout.Lines.Single().Glyphs;
        Assert.Equal([700, 695, 690, 670, 665, 661], glyphs.Select(glyph => Math.Round(glyph.Origin.Y, 6, MidpointRounding.AwayFromZero)));
        Assert.All(glyphs, glyph => Assert.Equal(100, glyph.Origin.X, 6));
        Assert.All(glyphs, glyph => Assert.True(glyph.IsVertical));
        Assert.All(glyphs, glyph => Assert.Equal(-90, glyph.Angle, 6));

        // The box of the glyph: as wide as the glyph (DW 1000), centered on the vertical origin by the position vector,
        // except CID 3 whose position vector moves it 2.5 points to the left of its 10 points
        Assert.Equal(new PdfRectangle(95, 695, 105, 700), Round(glyphs[0].Bounds));
        Assert.Equal(new PdfRectangle(97.5, 670, 107.5, 690), Round(glyphs[2].Bounds));
    }

    [Theory]
    [InlineData("/90ms-RKSJ-H", "<93FA967B8CEA41B1>", "\u65E5\u672C\u8A9EA\uFF71")]
    [InlineData("/90ms-RKSJ-V", "<93FA967B>", "\u65E5\u672C")]
    [InlineData("/EUC-H", "<C6FCCBDC>", "\u65E5\u672C")]
    [InlineData("/H", "<467C4B5C>", "\u65E5\u672C")]
    [InlineData("/UniJIS-UCS2-H", "<65E5672C>", "\u65E5\u672C")]
    [InlineData("/UniJIS-UCS2-V", "<65E5672C>", "\u65E5\u672C")]
    [InlineData("/UniJIS-UTF16-H", "<65E5D840DC0B>", "\u65E5\U0002000B")]
    [InlineData("/UniJIS-UTF32-H", "<000065E50002000B>", "\u65E5\U0002000B")]
    [InlineData("/UniJIS-UTF8-H", "<E697A541>", "\u65E5A")]
    [InlineData("/GBK-EUC-H", "<D6D0CEC4>", "\u4E2D\u6587")]
    [InlineData("/GB-EUC-V", "<D6D0CEC4>", "\u4E2D\u6587")]
    [InlineData("/UniGB-UCS2-H", "<4E2D6587>", "\u4E2D\u6587")]
    [InlineData("/ETen-B5-H", "<A4A4A4E5>", "\u4E2D\u6587")]
    [InlineData("/UniCNS-UTF16-V", "<4E2D6587>", "\u4E2D\u6587")]
    [InlineData("/KSCms-UHC-H", "<C7D1B1DB>", "\uD55C\uAE00")]
    [InlineData("/UniKS-UCS2-H", "<D55CAE00>", "\uD55C\uAE00")]
    public void PredefinedCMapsWithoutToUnicode(string encoding, string codes, string expected)
    {
        var document = OpenComposite($"BT /F1 10 Tf 100 700 Td {codes} Tj ET", "/Encoding " + encoding);

        var layout = document.Pages[0].ExtractTextLayout();

        Assert.Equal(expected, layout.Text);
        Assert.All(layout.Lines.SelectMany(line => line.Glyphs), glyph => Assert.Equal(encoding.EndsWith('V', StringComparison.Ordinal), glyph.IsVertical));
    }

    [Fact]
    public void TheSecondCodesOfTheIbmExtensionsHaveTheirCharacters()
    {
        // The rows 0xED and 0xEE of code page 932 repeat the IBM extensions of the rows 0xFA to 0xFC, which come after the
        // Roman numerals and seven signs: the kanji in the same order, then the numerals, and four of the signs
        var charset = CMapCharset.CodePage(932);
        var kanji = Decode(0xFA5C, 0xFC4B);
        Assert.HasCount(360, kanji);

        var expected = new Dictionary<uint, string>();
        foreach (var (code, text) in Codes(0xED40, 0xEEEC).Zip(kanji))
        {
            expected.Add(code, text);
        }

        for (var i = 0; i < 10; i++)
        {
            expected.Add(0xEEEF + (uint)i, ((char)(0x2170 + i)).ToString());
        }

        expected.Add(0xEEF9, "\uFFE2");
        expected.Add(0xEEFA, "\uFFE4");
        expected.Add(0xEEFB, "\uFF07");
        expected.Add(0xEEFC, "\uFF02");
        Assert.Equal("\u7E8A", expected[0xED40]);
        Assert.Equal("\u590B", expected[0xED83]);
        Assert.Equal("\u8448", expected[0xEE7B]);

        foreach (var code in Codes(0xED40, 0xEEFC))
        {
            Assert.Equal(expected.GetValueOrDefault(code), charset.Decode(code, 2));
        }

        List<string> Decode(uint first, uint last) => [.. Codes(first, last).Select(code => charset.Decode(code, 2)!)];

        static IEnumerable<uint> Codes(uint first, uint last)
        {
            for (var code = first; code <= last; code++)
            {
                if ((code & 0xFF) is >= 0x40 and <= 0xFC and not 0x7F)
                    yield return code;
            }
        }
    }

    [Theory]
    [InlineData(932, 0x8145u, "\u30FB")] // The katakana middle dot, the default character of the code page
    [InlineData(932, 0x8148u, "\uFF1F")]
    [InlineData(932, 0xEEEDu, null)]
    [InlineData(932, 0x81ADu, null)]
    [InlineData(20932, 0xA9A1u, null)]
    [InlineData(950, 0xA2CCu, "\u5341")]
    [InlineData(950, 0xA2CEu, "\u5345")]
    [InlineData(950, 0xA2A4u, "\u2550")]
    [InlineData(950, 0xF9FAu, "\u256D")]
    [InlineData(950, 0xA3FEu, null)]
    [InlineData(936, 0xA2A1u, "\u2170")]
    public void CodePagesOfThePredefinedCMaps(int codePage, uint code, string? expected) => Assert.Equal(expected, CMapCharset.CodePage(codePage).Decode(code, 2));

    [Theory]
    [InlineData("Japan1", "<0022002300240CD4>", "ABC\u65E5")]
    [InlineData("GB1", "<0022002300240501>", "ABC\u803B")]
    [InlineData("CNS1", "<0022002300240300>", "ABC\u4ED9")]
    [InlineData("Korea1", "<002200230024088E>", "ABC\uC0AC")]
    [InlineData("Japan1", "<0465027905511D35>", "\u4E9C\u3000\u73C2\u7464")] // The first and the last kanji of JIS X 0208, and an ideographic space
    [InlineData("Japan1", "<20A720F4211A220D>", "\u7E8A\u5BEC\u6609\u9ED1")] // The kanji of the IBM extensions
    [InlineData("GB1", "<03AC125612571E16>", "\u554A\u5EA7\u4E8D\u9F44")] // The ends of the two levels of GB 2312
    [InlineData("CNS1", "<0253176B176C354D>", "\u4E00\u7C72\u4E42\u9F98")] // The ends of the two levels of Big Five
    [InlineData("Korea1", "<043E0D6B0D6C1F772475>", "\uAC00\uD79D\u4F3D\u8A70\uAC02")] // The ends of the hangul and the hanja of KS X 1001, and a syllable of code page 949
    [InlineData("Japan1", "<358A2201>", "\U00020BB7\u9AD9")] // The kanji of the supplements, one of them outside the basic multilingual plane
    [InlineData("GB1", "<2174>", "\u9AD4")] // A traditional character
    [InlineData("CNS1", "<3E89>", "\u55BA")] // A character of the Hong Kong supplement
    [InlineData("KR", "<0022002300DD>", "AB\uAC00")]
    [InlineData("Japan1", "<1ECF1ED0>", "\u3001\u3002")] // The glyphs of the vertical writing mode have the characters of the text
    [InlineData("Japan1", "<00E8011B>", "!T")] // The half-width letters
    [InlineData("Identity", "<0022002300240CD4>", "")]
    [InlineData("Japan1", "<00005000FFFF>", "")] // The CID 0, and CIDs without a known character
    public void TheCidsOfTheCharacterCollectionsHaveTheirCharacters(string ordering, string codes, string expected)
    {
        foreach (var encoding in (ReadOnlySpan<string>)["Identity-H", "Identity-V"])
        {
            Assert.Equal(expected, Open("/Encoding /" + encoding).Pages[0].ExtractText());
        }

        // An embedded CMap gives the CIDs too; those of an encoding that is not known are not the CIDs of the collection
        Assert.Equal(expected, Open("/Encoding 6 0 R", (6, HandWrittenPdf.Stream("begincmap 1 begincodespacerange <0000> <FFFF> endcodespacerange 1 begincidrange <0000> <FFFF> 0 endcidrange endcmap", "/Type /CMap /CMapName /Custom"))).Pages[0].ExtractText());
        Assert.Equal("", Open("/Encoding /Unknown-H").Pages[0].ExtractText());
        Assert.Equal("", Open("/Encoding /Identity-H", registry: "Other").Pages[0].ExtractText());

        PdfDocument Open(string encoding, (int Number, string Body)? encodingStream = null, string registry = "Adobe") => OpenComposite("BT /F1 12 Tf 50 700 Td " + codes + " Tj ET", encoding, encodingStream: encodingStream, registry: registry, ordering: ordering);
    }

    [Fact]
    public void TheToUnicodeMapWinsOverTheCharacterCollection()
    {
        var document = OpenComposite("BT /F1 12 Tf 50 700 Td <002200230CD4> Tj ET", toUnicode: "begincmap 1 begincodespacerange <0000> <FFFF> endcodespacerange 1 beginbfchar <0022> <0058> endbfchar endcmap", ordering: "Japan1");

        Assert.Equal("XB\u65E5", document.Pages[0].ExtractText());
    }

    [Fact]
    public void TheTextOfTheCharacterCollectionsIsRedacted()
    {
        var document = OpenComposite("BT /F1 12 Tf 50 700 Td <0022002300240CD4> Tj ET", ordering: "Japan1");

        Assert.Equal(1, document.RedactText("C\u65E5").MatchCount);

        var redacted = PdfDocument.Open(document.ToByteArray()).Pages[0];
        Assert.Equal("AB", redacted.ExtractText());
        Assert.DoesNotContain("0CD4", Encoding.Latin1.GetString(redacted.GetContentData()), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("90ms-RKSJ-H", "Japan1", new byte[] { (byte)'A' }, 264)]
    [InlineData("90msp-RKSJ-H", "Japan1", new byte[] { (byte)'A' }, 34)]
    [InlineData("90ms-RKSJ-V", "Japan1", new byte[] { 0x93, 0xFA }, 3284)]
    [InlineData("UniJIS-UTF16-H", "Japan1", new byte[] { 0, (byte)'A' }, 34)]
    [InlineData("UniJIS-UCS2-HW-H", "Japan1", new byte[] { 0, (byte)'A' }, 264)]
    [InlineData("UniJIS-UTF16-H", "Japan1", new byte[] { 0x65, 0xE5 }, 3284)]
    [InlineData("GBK-EUC-H", "GB1", new byte[] { (byte)'A' }, 846)]
    [InlineData("GBK-EUC-H", "GB1", new byte[] { (byte)' ' }, 7716)]
    [InlineData("ETen-B5-H", "CNS1", new byte[] { (byte)'A' }, 13681)]
    [InlineData("KSCms-UHC-HW-H", "Korea1", new byte[] { (byte)'A' }, 8127)]
    [InlineData("GBKp-EUC-H", "GB1", new byte[] { (byte)'A' }, 34)]
    [InlineData("UniKS-UCS2-H", "Korea1", new byte[] { 0xAC, 0x00 }, 1086)]
    [InlineData("90ms-RKSJ-H", "Identity", new byte[] { (byte)'A' }, 0)]
    public void ThePredefinedCMapsGiveTheCidsOfTheirCharacters(string encoding, string ordering, byte[] bytes, int expected)
    {
        var width = string.Create(CultureInfo.InvariantCulture, $"/W [{expected} [250]] /W2 [{expected} [-700 100 800]]");
        var document = OpenComposite("", "/Encoding /" + encoding, width, ordering: ordering);
        var font = document.Pages[0].Resources!.Get<PdfDictionary>(PdfNames.Font)!.Get<PdfDictionary>(PdfName.Create("F1"))!;
        var decoder = (CompositeFontDecoder)PdfFontDecoder.Create(font, new DerivedObjectCache());

        var (code, length) = decoder.ReadCode(bytes);

        Assert.Equal(bytes.Length, length);
        Assert.Equal(expected, decoder.GetCid(code));
        Assert.Equal(expected != 0 ? 0.25 : 1, decoder.GetWidth(code));
        Assert.Equal(expected != 0 ? -0.7 : -1, decoder.GetVerticalMetrics(code).Advance);
    }

    [Fact]
    public void PredefinedCMapsSplitMixedLengthCodes()
    {
        var cmap = CMap.TryGetPredefined("90ms-RKSJ-H")!;

        Assert.Equal((0x41u, 1), cmap.ReadCode([0x41, 0x93, 0xFA]));
        Assert.Equal((0x93FAu, 2), cmap.ReadCode([0x93, 0xFA, 0x41]));
        Assert.Equal((0xB1u, 1), cmap.ReadCode([0xB1, 0x93]));
        Assert.Null(cmap.GetCid(0x93FA, 2));
        Assert.False(cmap.IsVertical);
        Assert.True(CMap.TryGetPredefined("90ms-RKSJ-V")!.IsVertical);
        Assert.True(CMap.TryGetPredefined("V")!.IsVertical);
        Assert.Null(CMap.TryGetPredefined("Unknown-H"));
    }

    [Fact]
    public void LigaturesAreExpandedOnRequest()
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Resources << /Font << /F1 4 0 R /F2 5 0 R >> >> /Contents 6 0 R >>")
            .Add(4, "<< /Type /Font /Subtype /Type1 /BaseFont /Times-Roman /Encoding << /Differences [1 /fi /ffl /f_f] >> >>")
            .Add(5, "<< /Type /Font /Subtype /Type1 /BaseFont /Times-Roman /ToUnicode 7 0 R >>")
            .Add(6, HandWrittenPdf.Stream("BT /F1 12 Tf 72 720 Td (o\\001ce wa\\002e \\003) Tj /F2 12 Tf (\\001) Tj ET"))
            .Add(7, HandWrittenPdf.Stream("begincmap 1 begincodespacerange <00> <FF> endcodespacerange 1 beginbfchar <01> <FB03> endbfchar endcmap"));
        var page = PdfDocument.Open(file.ToArray()).Pages[0];

        Assert.Equal("o\uFB01ce wa\uFB04e ff\uFB03", page.ExtractText());
        Assert.Equal("o\uFB01ce wa\uFB04e ff\uFB03", page.ExtractText(PdfTextExtractionOptions.Default));
        var options = new PdfTextExtractionOptions { ExpandLigatures = true };
        Assert.Equal("ofice waffle ffffi", page.ExtractText(options));
        Assert.Equal("ofice waffle ffffi", page.ExtractTextLayout(options).Text);
    }

    [Fact]
    public void LayoutOfHorizontalText()
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Resources << /Font << /F1 4 0 R /F2 5 0 R >> >> /Contents 6 0 R >>")
            .Add(4, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>")
            .Add(5, "<< /Type /Font /Subtype /Type1 /BaseFont /Custom /FirstChar 65 /Widths [500] /FontDescriptor << /Type /FontDescriptor /FontName /Custom /Flags 32 /Ascent 700 /Descent -300 >> >>")
            .Add(6, HandWrittenPdf.Stream("BT /F1 12 Tf 72 720 Td (Hi you) Tj ET BT 2 0 0 2 0 0 Tm /F2 10 Tf 50 300 Td (AA) Tj ET"));

        var layout = PdfDocument.Open(file.ToArray()).Pages[0].ExtractTextLayout();

        Assert.Equal("Hi you\nAA", layout.Text);
        Assert.Equal(["Hi you", "AA"], layout.Lines.Select(line => line.Text));
        var first = layout.Lines[0];
        Assert.Equal(["Hi", "you"], first.Words.Select(word => word.Text));
        Assert.Equal(6, first.Glyphs.Count);

        // H is 722 units wide; Helvetica has no font descriptor: an ascent of 0.8 and a descent of -0.2
        var h = first.Glyphs[0];
        Assert.Equal("H", h.Text);
        Assert.Equal("Helvetica", h.FontName);
        Assert.Equal(12, h.FontSize, 6);
        Assert.Equal(0, h.Angle, 6);
        Assert.Equal(new PdfPoint(72, 720), h.Origin);
        Assert.Equal(new PdfRectangle(72, 717.6, 80.664, 729.6), Round(h.Bounds));
        Assert.Equal(80.664, Math.Round(h.End.X, 6, MidpointRounding.AwayFromZero));
        Assert.Equal(Round(first.Words[0].Bounds), new PdfRectangle(72, 717.6, Math.Round(first.Glyphs[1].Bounds.Right, 6, MidpointRounding.AwayFromZero), 729.6));

        // The text matrix scales by 2: the font size is 20 in user space, the descriptor gives the ascent and descent
        var a = layout.Lines[1].Glyphs[0];
        Assert.Equal(20, a.FontSize, 6);
        Assert.Equal(new PdfRectangle(100, 594, 110, 614), Round(a.Bounds));
        Assert.Equal(new PdfRectangle(100, 594, 120, 614), Round(layout.Lines[1].Bounds));
    }

    [Fact]
    public void LayoutOfRotatedText()
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>")
            .Add(4, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>")
            .Add(5, HandWrittenPdf.Stream("BT /F1 12 Tf 0 1 -1 0 300 300 Tm (Up) Tj ET q 0 -1 1 0 0 0 cm BT /F1 10 Tf -100 50 Td (D) Tj ET Q"));

        var layout = PdfDocument.Open(file.ToArray()).Pages[0].ExtractTextLayout();

        Assert.Equal("Up\nD", layout.Text);
        var u = layout.Lines[0].Glyphs[0];
        Assert.Equal(90, u.Angle, 6);
        Assert.Equal(new PdfPoint(300, 300), Round(u.Origin));
        Assert.Equal(new PdfRectangle(290.4, 300, 302.4, 308.664), Round(u.Bounds));

        // The transformation matrix turns clockwise: the text goes down
        var d = layout.Lines[1].Glyphs[0];
        Assert.Equal(-90, d.Angle, 6);
        Assert.Equal(new PdfPoint(50, 100), Round(d.Origin));
        Assert.Equal(new PdfRectangle(48, 92.78, 58, 100), Round(d.Bounds));
    }

    [Fact]
    public void LayoutOfReplacementText()
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>")
            .Add(4, "<< /Type /Font /Subtype /Type1 /BaseFont /Courier >>")
            .Add(5, HandWrittenPdf.Stream("BT /F1 10 Tf 100 700 Td /Span << /ActualText (xyz) >> BDC (ab) Tj EMC ET"));

        var layout = PdfDocument.Open(file.ToArray()).Pages[0].ExtractTextLayout();

        var glyph = layout.Lines.Single().Glyphs.Single();
        Assert.Equal("xyz", glyph.Text);
        Assert.Equal(new PdfRectangle(100, 698, 112, 708), Round(glyph.Bounds));
    }

    [Theory]
    [InlineData("[(ab) 600] TJ", 106)]
    [InlineData("[(ab) 900] TJ", 106)]
    [InlineData("[(ab) 300] TJ", 109)]
    [InlineData("[(ab) -300] TJ", 112)]
    [InlineData("[(a) 600 (b)] TJ", 106)]
    [InlineData("[(ab) 300 300] TJ", 106)]
    [InlineData("[(ab) 300 () 300] TJ", 106)]
    [InlineData("[(ab) -300 300] TJ", 112)]
    [InlineData("[(ab) 600 -300] TJ", 109)]
    [InlineData("(ab) Tj 20 0 Td [() 300] TJ", 112)]
    public void LayoutOfReplacementTextEndsWhereTheAdjustmentsMoveTheLastGlyph(string operators, double end)
    {
        // A glyph whose advance a TJ adjustment cancels (a variation selector shaped with a glyph of zero advance) does not
        // widen the replacement text; an adjustment that moves the next glyph away is a gap, not part of the glyph
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>")
            .Add(4, "<< /Type /Font /Subtype /Type1 /BaseFont /Courier >>")
            .Add(5, HandWrittenPdf.Stream("BT /F1 10 Tf 100 700 Td /Span << /ActualText (xy) >> BDC " + operators + " EMC ET"));

        var layout = PdfDocument.Open(file.ToArray()).Pages[0].ExtractTextLayout();

        var glyph = layout.Lines.Single().Glyphs.Single();
        Assert.Equal("xy", glyph.Text);
        Assert.Equal(new PdfRectangle(100, 698, end, 708), Round(glyph.Bounds));
        Assert.Equal(end, glyph.End.X, 6);
    }

    [Fact]
    public void LayoutOfReplacementTextKeepsItsTextWhenShorteningNearTheLargestCoordinates()
    {
        // The end of the glyph is 1.6e308 and the shortened end 1.3e308: computing it from the end must not go through infinity
        var large = "1" + new string('0', 308);
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>")
            .Add(4, "<< /Type /Font /Subtype /Type1 /BaseFont /Courier >>")
            .Add(5, HandWrittenPdf.Stream("BT /F1 1 Tf " + large + " 0 0 1 " + large + " 0 Tm /Span << /ActualText (xy) >> BDC [(a) 300] TJ EMC ET"));

        var layout = PdfDocument.Open(file.ToArray()).Pages[0].ExtractTextLayout();

        var glyph = layout.Lines.Single().Glyphs.Single();
        Assert.Equal("xy", glyph.Text);
        Assert.Equal(1.3e308, glyph.End.X, 1e294);
    }

    [Fact]
    public void ContentOrderHasOneBlock()
    {
        var layout = ExtractWithHelvetica("BT /F1 10 Tf 72 700 Td (One) Tj 0 -12 Td (Two) Tj ET");

        Assert.Equal("One\nTwo", Assert.Single(layout.Blocks).Text);
        Assert.Empty(ExtractWithHelvetica("").Blocks);
    }

    [Fact]
    public void LayoutOrderReadsTheColumnsOneAfterTheOther()
    {
        // The content paints the lines of both columns from left to right, between a title and a footer that cross the gutter
        const string Content = """
            BT /F1 16 Tf 72 740 Td (A title that spans the two columns of the page) Tj ET
            BT /F1 10 Tf 72 700 Td (Left one) Tj 248 0 Td (Right one) Tj -248 -12 Td (Left two) Tj 248 0 Td (Right two) Tj -248 -12 Td (Left three) Tj ET
            BT /F1 10 Tf 72 600 Td (The footer of the page goes from the left margin to the right column.) Tj ET
            """;

        Assert.Equal("A title that spans the two columns of the page\nLeft one Right one\nLeft two Right two\nLeft three\nThe footer of the page goes from the left margin to the right column.", ExtractWithHelvetica(Content).Text);

        var options = new PdfTextExtractionOptions { ReadingOrder = PdfTextReadingOrder.Layout };
        var layout = ExtractWithHelvetica(Content, options);
        Assert.Equal("A title that spans the two columns of the page\nLeft one\nLeft two\nLeft three\nRight one\nRight two\nThe footer of the page goes from the left margin to the right column.", layout.Text);
        Assert.Equal(["A title that spans the two columns of the page", "Left one\nLeft two\nLeft three", "Right one\nRight two", "The footer of the page goes from the left margin to the right column."], layout.Blocks.Select(block => block.Text));
        Assert.Equal(layout.Lines, layout.Blocks.SelectMany(block => block.Lines));
        Assert.Equal(["Right", "one"], layout.Lines[4].Words.Select(word => word.Text));
        Assert.Equal(320, layout.Blocks[2].Bounds.Left);
        Assert.Equal(686, layout.Blocks[2].Bounds.Bottom, 6);
        Assert.Equal(708, layout.Blocks[2].Bounds.Top, 6);
        Assert.Equal(layout.Text, OpenWithHelvetica(Content).ExtractText(options));
    }

    [Fact]
    public void LayoutOrderOfAStaircaseOfLines()
    {
        // Each line is under the previous one and to its right, over a wide line: the gutters of the lines read so far are
        // kept, not merged again for each line
        const int Count = 5_000;
        var content = new StringBuilder("BT ");
        for (var i = 0; i < Count; i++)
        {
            content.Append(CultureInfo.InvariantCulture, $"/F1 1 Tf 1 0 0 1 {i * 3} {-i * 3} Tm (a) Tj\n");
        }

        content.Append(CultureInfo.InvariantCulture, $"{Count * 6} 0 0 1 0 {-(Count * 3) - 10} Tm (b) Tj ET");
        var page = OpenWithHelvetica(content.ToString());
        Assert.HasCount(Count + 1, page.ExtractTextLayout().Lines);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var layout = page.ExtractTextLayout(new PdfTextExtractionOptions { ReadingOrder = PdfTextReadingOrder.Layout });
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(string.Concat(Enumerable.Repeat("a\n", Count)) + "b", layout.Text);
        Assert.True(allocated < 50_000_000, $"{allocated} bytes are allocated");
    }

    [Fact]
    public void LayoutOrderJoinsTheColumnsCutByAlignedParagraphGaps()
    {
        // The gap between the paragraphs is at the same height in both columns: it crosses the page from left to right
        const string Content = """
            BT /F1 16 Tf 72 740 Td (A title that spans the two columns of the page) Tj ET
            BT /F1 10 Tf 72 700 Td (L1) Tj 248 0 Td (R1) Tj -248 -12 Td (L2) Tj 248 0 Td (R2) Tj -248 -28 Td (L3) Tj 248 0 Td (R3) Tj -248 -12 Td (L4) Tj 248 0 Td (R4) Tj ET
            """;

        var layout = ExtractWithHelvetica(Content, new PdfTextExtractionOptions { ReadingOrder = PdfTextReadingOrder.Layout });

        Assert.Equal(["A title that spans the two columns of the page", "L1\nL2", "L3\nL4", "R1\nR2", "R3\nR4"], layout.Blocks.Select(block => block.Text));
    }

    [Fact]
    public void LayoutOrderKeepsTheWideGapsOfALine()
    {
        // A justified line has a gap wider than a column gap, but the next line crosses it: it is not a gutter
        const string Content = "BT /F1 10 Tf 72 700 Td [(Some words) -3000 (more words)] TJ 0 -12 Td (A second line of text that is long) Tj 0 -12 Td [(Last) -2500 (line)] TJ ET";

        var layout = ExtractWithHelvetica(Content, new PdfTextExtractionOptions { ReadingOrder = PdfTextReadingOrder.Layout });

        Assert.Equal("Some words more words\nA second line of text that is long\nLast line", layout.Text);
        Assert.Single(layout.Blocks);
        Assert.Equal(["Some", "words", "more", "words"], layout.Lines[0].Words.Select(word => word.Text));
    }

    [Fact]
    public void LayoutOrderFollowsTheRotationOfThePage()
    {
        // The page turns by 90 degrees: the text painted upward is horizontal on the displayed page, and the user space
        // y axis goes from left to right
        const string Content = """
            BT /F1 10 Tf
            0 1 -1 0 100 72 Tm (Left one) Tj 0 1 -1 0 100 320 Tm (Right one) Tj
            0 1 -1 0 112 72 Tm (Left two) Tj 0 1 -1 0 112 320 Tm (Right two) Tj
            ET
            """;

        var layout = ExtractWithHelvetica(Content, new PdfTextExtractionOptions { ReadingOrder = PdfTextReadingOrder.Layout }, rotate: 90);

        Assert.Equal("Left one\nLeft two\nRight one\nRight two", layout.Text);
        Assert.Equal(2, layout.Blocks.Count);
    }

    [Fact]
    public void LayoutOrderKeepsTheContentOrderOfVerticalText()
    {
        const string Content = "BT /F1 12 Tf 0 1 -1 0 300 300 Tm (Up) Tj ET BT /F1 12 Tf 0 1 -1 0 320 300 Tm (Next) Tj ET";

        var layout = ExtractWithHelvetica(Content, new PdfTextExtractionOptions { ReadingOrder = PdfTextReadingOrder.Layout });

        Assert.Equal("Up\nNext", layout.Text);
    }

    // The codes a, b, c and d show the Hebrew letters alef, bet, gimel and dalet
    private const string Alef = "\u05D0";
    private const string Bet = "\u05D1";
    private const string Gimel = "\u05D2";
    private const string Dalet = "\u05D3";

    private static PdfPage OpenWithHebrewLetters(string content)
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>")
            .Add(4, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding /ToUnicode 6 0 R >>")
            .Add(5, HandWrittenPdf.Stream(content))
            .Add(6, HandWrittenPdf.Stream("begincmap 1 begincodespacerange <00> <FF> endcodespacerange 1 beginbfrange <61> <64> <05D0> endbfrange endcmap"));
        return PdfDocument.Open(file.ToArray()).Pages[0];
    }

    [Theory]
    [InlineData("[(a) 1112 (b) 1112 (c)] TJ", Alef + Bet + Gimel)] // In the order of the text, each glyph to the left of the previous one
    [InlineData("(cba) Tj", Alef + Bet + Gimel)] // In the order of the display, from left to right
    [InlineData("(ba) Tj -50 0 Td (dc) Tj", Alef + Bet + " " + Gimel + Dalet)] // Words written from right to left, on one line
    [InlineData("(12 ba) Tj", Alef + Bet + " 12")] // Numbers are written from left to right in right-to-left text
    [InlineData("(XY cba) Tj", Alef + Bet + Gimel + " XY")]
    [InlineData("(\\(a\\)) Tj", "(" + Alef + ")")] // The brackets are mirrored
    public void RightToLeftTextIsExtractedInTheOrderOfTheText(string operators, string expected)
    {
        var page = OpenWithHebrewLetters("BT /F1 10 Tf 150 700 Td " + operators + " ET");

        Assert.Equal(expected, page.ExtractText());
        Assert.Equal(expected, page.ExtractTextLayout().Text);
    }

    [Fact]
    public void RightToLeftLinesDoNotMirrorTheReplacementTexts()
    {
        // The replacement text is the text in logical order: only the bracket glyph is mirrored
        var page = OpenWithHebrewLetters("BT /F1 10 Tf 150 700 Td (\\() Tj /Span << /ActualText (\\() >> BDC (b) Tj EMC (a) Tj ET");

        Assert.Equal(Alef + "(" + ")", page.ExtractText());
        Assert.Equal(Alef + "(" + ")", page.ExtractTextLayout().Text);
    }

    [Fact]
    public void RightToLeftLinesWithAnEmptyReplacementText()
    {
        // An empty replacement text after a Hebrew glyph, on the same line
        var page = OpenWithHebrewLetters("BT /F1 10 Tf 150 700 Td (a) Tj /Span << /ActualText () >> BDC EMC ET");

        Assert.Equal(Alef, page.ExtractText());
        Assert.Equal(Alef, page.ExtractTextLayout().Text);
    }

    // The codes A, B, C and D show the Hebrew letters shin, lamed, vav and final mem, 0.6 em wide; a, b and c the points
    // qamats, shin dot and holam, which have no width
    private static PdfPage OpenWithHebrewPoints(string content)
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>")
            .Add(4, "<< /Type /Font /Subtype /TrueType /BaseFont /Custom /FirstChar 65 /Widths [600 600 600 600 " + string.Concat(Enumerable.Repeat("0 ", 28)) + "0 0 0 600 2] /ToUnicode 6 0 R >>")
            .Add(5, HandWrittenPdf.Stream(content))
            .Add(6, HandWrittenPdf.Stream("begincmap 1 begincodespacerange <00> <FF> endcodespacerange 9 beginbfchar <41> <05E9> <42> <05DC> <43> <05D5> <44> <05DD> <61> <05B8> <62> <05C1> <63> <05B9> <64> <FC60> <65> <064B> endbfchar endcmap"));
        return PdfDocument.Open(file.ToArray()).Pages[0];
    }

    private const string PointedShin = "\u05E9\u05B8";

    [Theory]
    [InlineData("(A) Tj 1 0 0 1 121 700 Tm (a) Tj 1 0 0 1 112 700 Tm (B) Tj 1 0 0 1 106 700 Tm (C) Tj 1 0 0 1 100 700 Tm (D) Tj", PointedShin + "\u05DC\u05D5\u05DD")] // In the order of the text
    [InlineData("1 0 0 1 100 700 Tm (DCB) Tj 1 0 0 1 121 700 Tm (a) Tj 1 0 0 1 118 700 Tm (A) Tj", PointedShin + "\u05DC\u05D5\u05DD")] // In the order of the display, the point first
    [InlineData("1 0 0 1 100 700 Tm (DCBA) Tj 1 0 0 1 121 700 Tm (a) Tj", PointedShin + "\u05DC\u05D5\u05DD")]
    [InlineData("(A) Tj 1 0 0 1 118 700 Tm (a) Tj 1 0 0 1 112 700 Tm (B) Tj", PointedShin + "\u05DC")] // The point at the edge of two letters is the point of the one before it
    [InlineData("(A) Tj 1 0 0 1 123 700 Tm (b) Tj 1 0 0 1 121 700 Tm (a) Tj 1 0 0 1 112 700 Tm (B) Tj 1 0 0 1 106 700 Tm (C) Tj 1 0 0 1 106 700 Tm (c) Tj", "\u05E9\u05C1\u05B8\u05DC\u05D5\u05B9")] // Several points keep their order
    [InlineData("(A) Tj 1 0 0 1 121 700 Tm (a) Tj 1 0 0 1 108 700 Tm (B) Tj", PointedShin + " \u05DC")]
    [InlineData("1 0 0 1 100 700 Tm (DaCB) Tj", "\u05DC\u05D5\u05B8\u05DD")] // In the order of the display, the point at the end of the previous letter
    [InlineData("1 0 0 1 100 700 Tm [(Da) 100 (C) 50 (B)] TJ", "\u05DC\u05D5\u05B8\u05DD")]
    [InlineData("1 0 0 1 100 700 Tm (BabA) Tj", "\u05E9\u05C1\u05B8\u05DC")] // Several points in the order of the display
    [InlineData("1 0 0 1 100 700 Tm (B) Tj 1 0 0 1 110 700 Tm (abA) Tj", "\u05E9\u05C1\u05B8 \u05DC")]
    [InlineData("1 0 0 1 100 700 Tm (abA) Tj", "\u05E9\u05C1\u05B8")]
    [InlineData("1 0 0 1 100 700 Tm (DeCB) Tj", "\u05DC\u05D5\u064B\u05DD")] // The point has a width: it ends at the start of its letter
    [InlineData("1 0 0 1 100 700 Tm [(Dd) 601 (CB)] TJ", "\u05DC\u05D5\uFC60\u05DD")] // A ligature of two points
    [InlineData("1 0 0 1 100 700 Tm (BAa) Tj", PointedShin + "\u05DC")]
    [InlineData("(a) Tj", "\u05B8")] // A point without a letter
    public void ThePointsOfRightToLeftTextFollowTheirLetters(string operators, string expected)
    {
        var page = OpenWithHebrewPoints("BT /F1 10 Tf 1 0 0 1 118 700 Tm " + operators + " ET");

        Assert.Equal(expected, page.ExtractText());
        Assert.Equal(expected, page.ExtractTextLayout().Text);
        Assert.Single(page.FindText(expected));
    }

    [Theory]
    [InlineData("1 0 0 1 109 700 Tm (a) Tj 1 0 0 1 106 700 Tm (A) Tj")]
    [InlineData("1 0 0 1 106 700 Tm (A) Tj 1 0 0 1 109 700 Tm (a) Tj")]
    [InlineData("4 Tc 1 0 0 1 106 700 Tm (A) Tj 1 0 0 1 109 700 Tm (a) Tj")]
    public void ReplacementTextsHaveTheExtentOfTheirGlyphs(string cluster)
    {
        // The word is painted from right to left (a letter on each side of the cluster), each letter against the previous one
        var page = OpenWithHebrewPoints("BT /F1 10 Tf 1 0 0 1 112 700 Tm (C) Tj /Span << /ActualText <FEFF05E905B8> >> BDC " + cluster + " EMC 0 Tc 1 0 0 1 100 700 Tm (B) Tj ET");

        Assert.Equal("\u05D5" + PointedShin + "\u05DC", page.ExtractText());
        Assert.Single(page.FindText(PointedShin + "\u05DC"));
    }

    [Fact]
    public void ReplacementTextOfSeveralLinesEndsOnItsLastLine()
    {
        // The first line is longer than the last one: the text after the sequence is on the last line, not before its end
        var page = OpenWithHelvetica("BT /F1 10 Tf 50 700 Td /Span << /ActualText (Several words) >> BDC (A long line of glyphs) Tj 0 -12 Td (end) Tj EMC ( next) Tj ET");

        Assert.Equal("Several words next", page.ExtractText());
    }

    [Theory]
    [InlineData("(Cafe) Tj 1 0 0 1 72 700 Tm <B4> Tj 1 0 0 1 74.34 700 Tm (s) Tj", "Cafe\u0301s")] // The accent is painted over the letter: the next letter follows the letter
    [InlineData("(Cafe) Tj 1 0 0 1 72 700 Tm <B4> Tj 1 0 0 1 79 700 Tm (s) Tj", "Cafe\u0301 s")]
    public void GapsAreMeasuredFromTheLetterOfAMark(string operators, string expected)
    {
        var page = OpenWithFont("BT /F1 10 Tf 1 0 0 1 54.44 700 Tm " + operators + " ET", "/Subtype /TrueType /BaseFont /Custom /FirstChar 67 /Widths [500 " + string.Concat(Enumerable.Repeat("500 ", 112)) + "0] /Encoding << /BaseEncoding /WinAnsiEncoding /Differences [180 /acutecomb] >>");

        Assert.Equal(expected, page.ExtractText());
    }

    [Fact]
    public void RightToLeftLinesKeepTheirWordsInTheOrderOfTheText()
    {
        var page = OpenWithHebrewLetters("BT /F1 10 Tf 150 700 Td (ba) Tj -50 0 Td (dc) Tj ET BT /F1 10 Tf 100 680 Td (Next line) Tj ET");

        var layout = page.ExtractTextLayout();

        Assert.Equal(Alef + Bet + " " + Gimel + Dalet + "\nNext line", layout.Text);
        Assert.Equal([Alef + Bet, Gimel + Dalet], layout.Lines[0].Words.Select(word => word.Text));
        Assert.Equal([Alef, Bet, Gimel, Dalet], layout.Lines[0].Glyphs.Where(glyph => glyph.Text != " ").Select(glyph => glyph.Text));
        Assert.Equal(["Next", "line"], layout.Lines[1].Words.Select(word => word.Text));
    }

    [Fact]
    public void TextArraysPlaceTheGlyphsWithTheirAdjustments()
    {
        var layout = ExtractWithHelvetica("BT /F1 10 Tf 72 700 Td [(A) -500 (B) 250.5 (C)] TJ 2 Tz [(D) -1e3 (E)] TJ ET");

        var glyphs = layout.Lines.Single().Glyphs;
        Assert.Equal(["A", "B", "C", "D", "E"], glyphs.Select(glyph => glyph.Text));
        Assert.Equal(72, glyphs[0].Origin.X, 6);
        Assert.Equal(83.67, glyphs[1].Origin.X, 6);
        Assert.Equal(87.835, glyphs[2].Origin.X, 6);
        Assert.Equal(87.835 + 7.22, glyphs[3].Origin.X, 6);
        Assert.Equal(87.835 + 7.22 + 0.1444, glyphs[4].Origin.X, 6);
        Assert.Equal(700, glyphs[4].Origin.Y, 6);
    }

    private static PdfTextLayout ExtractWithHelvetica(string content, PdfTextExtractionOptions? options = null, int rotate = 0) => OpenWithHelvetica(content, rotate).ExtractTextLayout(options);

    private static PdfPage OpenWithHelvetica(string content, int rotate = 0)
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Rotate {rotate} /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>")
            .Add(4, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>")
            .Add(5, HandWrittenPdf.Stream(content.ReplaceLineEndings("\n")));

        return PdfDocument.Open(file.ToArray()).Pages[0];
    }

    [Theory]
    [InlineData(65, 900)]
    [InlineData(4294967361, 667)]
    [InlineData(-4294967231, 667)]
    public void TheWidthsOfASimpleFontStartAtItsFirstCharacter(long firstChar, double expectedWidth)
    {
        // A /FirstChar outside the range of the codes does not wrap to a code: the widths of the dictionary are not used
        var document = new PdfDocument();
        var font = new PdfDictionary
        {
            [PdfNames.Type] = PdfNames.Font,
            [PdfNames.Subtype] = PdfName.Create("Type1"),
            [PdfName.Create("BaseFont")] = PdfName.Create("Helvetica"),
            [PdfNames.FirstChar] = PdfInteger.Get(firstChar),
            [PdfName.Create("Widths")] = PdfArray.FromNumbers(900),
        };

        Assert.Equal(expectedWidth, document.TextDecoders.Get(font).GetWidth('A') * 1000, 6);
    }

    [Fact]
    public void TheLastRangeOfACodeGivesItsValue()
    {
        var random = 42u;
        for (var iteration = 0; iteration < 200; iteration++)
        {
            var map = new RangeMap<int>();
            var expected = new (int Value, uint Low)?[64];
            var count = Next(12);
            for (var i = 0; i < count; i++)
            {
                var low = Next(64);
                var high = low + Next(64 - low);
                map.Add((uint)low, (uint)high, i);
                Array.Fill(expected, (i, (uint)low), low, high - low + 1);
            }

            map.Build();
            for (var code = 0u; code < 64; code++)
            {
                (int Value, uint Low)? actual = map.TryFind(code, out var value, out var low) ? (value, low) : null;
                Assert.Equal(expected[code], actual);
            }
        }

        // The same sequence on each run
        int Next(int maxValue)
        {
            random = unchecked((random * 1664525u) + 1013904223u);
            return (int)((random >> 16) % (uint)maxValue);
        }
    }

    [Fact]
    public void TheCMapsThatUseAnotherOneAddTheirMappingsToIt()
    {
        var used = new PdfStream(new PdfDictionary(), "1 begincodespacerange <00> <FF> endcodespacerange 1 beginbfrange <41> <43> <0061> endbfrange"u8.ToArray());
        var first = new PdfStream(new PdfDictionary { [PdfName.Create("UseCMap")] = used }, "1 beginbfchar <42> <0031> endbfchar"u8.ToArray());
        var second = new PdfStream(new PdfDictionary { [PdfName.Create("UseCMap")] = used }, "1 beginbfchar <44> <0032> endbfchar"u8.ToArray());
        var itself = new PdfStream(new PdfDictionary(), "1 beginbfchar <41> <0033> endbfchar"u8.ToArray());
        itself.Dictionary[PdfName.Create("UseCMap")] = itself;
        var cache = new DerivedObjectCache();

        // The mappings of a CMap are not added to the one it uses, which the others share
        Assert.Equal("a1c-", Read(first));
        Assert.Equal("abc2", Read(second));
        Assert.Equal("abc-", Read(used));
        Assert.Equal("3---", Read(itself));
        Assert.Same(CMap.Get(used, cache), CMap.Get(used, cache));

        string Read(PdfStream stream) => string.Concat(Enumerable.Range(0x41, 4).Select(code => CMap.Get(stream, cache)!.GetUnicode((uint)code, 1) ?? "-"));
    }

    [Fact]
    public void DecodersAreSharedByThePagesAndFollowTheChangesOfTheFont()
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R 6 0 R] /Count 2 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>")
            .Add(4, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /ToUnicode 7 0 R >>")
            .Add(5, HandWrittenPdf.Stream("BT /F1 12 Tf 72 720 Td (AB) Tj ET"))
            .Add(6, "<< /Type /Page /Parent 2 0 R /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>")
            .Add(7, HandWrittenPdf.Stream("begincmap 1 begincodespacerange <00> <FF> endcodespacerange 1 beginbfchar <41> <0058> endbfchar endcmap"));
        var document = PdfDocument.Open(file.ToArray());
        var font = document.Pages[0].Resources!.Get<PdfDictionary>(PdfNames.Font)!.Get<PdfDictionary>(PdfName.Create("F1"))!;

        Assert.Equal("XB", document.Pages[0].ExtractText());
        var decoder = document.TextDecoders.Get(font);
        Assert.Equal("XB", document.Pages[1].ExtractText());
        Assert.Same(decoder, document.TextDecoders.Get(font));

        // The data of the ToUnicode CMap changes
        font.Get<PdfStream>(PdfNames.ToUnicode)!.SetData("begincmap 1 begincodespacerange <00> <FF> endcodespacerange 1 beginbfchar <41> <0059> endbfchar endcmap"u8);
        Assert.Equal("YB", document.Pages[1].ExtractText());

        // An entry of the font dictionary changes
        font[PdfNames.ToUnicode] = null;
        Assert.Equal("AB", document.Pages[0].ExtractText());
        font[PdfNames.Encoding] = new PdfDictionary { [PdfNames.Differences] = new PdfArray(PdfInteger.Get(65), PdfName.Create("Z")) };
        Assert.Equal("ZB", document.Pages[0].ExtractText());
        font.Get<PdfDictionary>(PdfNames.Encoding)!.Get<PdfArray>(PdfNames.Differences)![1] = PdfName.Create("W");
        Assert.Equal("WB", document.Pages[1].ExtractText());
    }

    [Fact]
    public void ContentSplitInStreamsIsOneContent()
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Resources << /Font << /F1 4 0 R >> >> /Contents [5 0 R 6 0 R 7 0 R] >>")
            .Add(4, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")
            .Add(5, HandWrittenPdf.Stream("BT /F1 12 Tf 72 720"))
            .Add(6, HandWrittenPdf.Stream("Td (One) Tj 0 -20 Td", " /Filter /Unknown"))
            .Add(7, HandWrittenPdf.Stream("(Two) Tj ET"));

        Assert.Equal("Two", PdfDocument.Open(file.ToArray()).Pages[0].ExtractText());
    }

    [Fact]
    public void TrueTypeCmapFormat2()
    {
        // The high byte 0x81 starts two-byte codes (subheader 1); the other bytes are characters (subheader 0)
        var data = new List<byte>();
        AddUInt16(data, 2);
        AddUInt16(data, 0);
        AddUInt16(data, 0);
        for (var i = 0; i < 256; i++)
        {
            AddUInt16(data, i == 0x81 ? 8 : 0);
        }

        // Subheader 0: codes 0x41 and 0x42, glyphs 5 and 6; subheader 1: low bytes 0x40 and 0x41, glyphs 1 and 2 plus 10
        AddSubHeader(data, firstCode: 0x41, entryCount: 2, delta: 0, rangeOffset: 2 + 8);
        AddSubHeader(data, firstCode: 0x40, entryCount: 2, delta: 10, rangeOffset: 2 + 4);
        foreach (var glyph in new[] { 5, 6, 1, 2 })
        {
            AddUInt16(data, glyph);
        }

        var subtable = TrueTypeCmapSubtable.Read([.. data], 0)!;

        Assert.Equal(5, subtable.Map(0x41));
        Assert.Equal(6, subtable.Map(0x42));
        Assert.Equal(0, subtable.Map(0x43));
        Assert.Equal(0, subtable.Map(0x81));
        Assert.Equal(11, subtable.Map(0x8140));
        Assert.Equal(12, subtable.Map(0x8141));
        Assert.Equal(0, subtable.Map(0x8142));
        Assert.Equal(0, subtable.Map(0x4140));
        Assert.Equal(0, subtable.Map(0x10000));

        static void AddSubHeader(List<byte> data, int firstCode, int entryCount, int delta, int rangeOffset)
        {
            AddUInt16(data, firstCode);
            AddUInt16(data, entryCount);
            AddUInt16(data, delta);
            AddUInt16(data, rangeOffset);
        }
    }

    [Fact]
    public void TrueTypeCmapFormats12And13()
    {
        var format12 = TrueTypeCmapSubtable.Read(CreateGroups(12, (0x41, 0x43, 10), (0x4E00, 0x9FFF, 100), (0x10000, 0x10FFFF, 30000)), 0)!;
        var format13 = TrueTypeCmapSubtable.Read(CreateGroups(13, (0x41, 0x43, 10), (0x4E00, 0x9FFF, 100)), 0)!;

        Assert.Equal([10, 11, 12, 0], new[] { 0x41, 0x42, 0x43, 0x44 }.Select(format12.Map));
        Assert.Equal(100 + 0x5000 - 0x4E00, format12.Map(0x5000));
        Assert.Equal(30005, format12.Map(0x10005));
        Assert.Equal(0, format12.Map(0x10000 + 65536));
        Assert.Equal([10, 10, 10, 0], new[] { 0x41, 0x42, 0x43, 0x44 }.Select(format13.Map));
        Assert.Equal(100, format13.Map(0x9FFF));

        // Overlapping groups: the first one wins
        var overlapping = TrueTypeCmapSubtable.Read(CreateGroups(12, (0x50, 0x60, 1), (0x41, 0x55, 100)), 0)!;
        Assert.Equal([100, 1, 6], new[] { 0x41, 0x50, 0x55 }.Select(overlapping.Map));

        // A table shorter than its count of groups: the complete groups
        var truncated = CreateGroups(12, (0x41, 0x41, 7), (0x42, 0x42, 8));
        Assert.Equal(7, TrueTypeCmapSubtable.Read(truncated[..^4], 0)!.Map(0x41));
        Assert.Equal(0, TrueTypeCmapSubtable.Read(truncated[..^4], 0)!.Map(0x42));
        Assert.Null(TrueTypeCmapSubtable.Read(truncated[..10], 0));
        Assert.Null(TrueTypeCmapSubtable.Read([0, 99, 0, 0], 0));

        static byte[] CreateGroups(int format, params (int Start, int End, int Glyph)[] groups)
        {
            var data = new List<byte>();
            AddUInt16(data, format);
            AddUInt16(data, 0);
            AddUInt32(data, (uint)(16 + (groups.Length * 12)));
            AddUInt32(data, 0);
            AddUInt32(data, (uint)groups.Length);
            foreach (var (start, end, glyph) in groups)
            {
                AddUInt32(data, (uint)start);
                AddUInt32(data, (uint)end);
                AddUInt32(data, (uint)glyph);
            }

            return [.. data];
        }
    }

    [Fact]
    public void TrueTypeCmapFormat4()
    {
        var sorted = TrueTypeCmapSubtable.Read(CreateSegments((0x41, 0x43, 10 - 0x41), (0x61, 0x62, 20 - 0x61), (0xFFFF, 0xFFFF, 1)), 0)!;
        var unsorted = TrueTypeCmapSubtable.Read(CreateSegments((0x61, 0x62, 20 - 0x61), (0x41, 0x63, 10 - 0x41), (0xFFFF, 0xFFFF, 1)), 0)!;

        Assert.Equal([0, 10, 12, 0, 20, 21, 0, 0], new[] { 0x40, 0x41, 0x43, 0x44, 0x61, 0x62, 0x63, 0xFFFF }.Select(sorted.Map));
        Assert.Equal([10, 12, 20, 21, 10 - 0x41 + 0x63], new[] { 0x41, 0x43, 0x61, 0x62, 0x63 }.Select(unsorted.Map));

        static byte[] CreateSegments(params (int Start, int End, int Delta)[] segments)
        {
            var data = new List<byte>();
            AddUInt16(data, 4);
            AddUInt16(data, 16 + (segments.Length * 8));
            AddUInt16(data, 0);
            AddUInt16(data, segments.Length * 2);
            AddUInt16(data, 0);
            AddUInt16(data, 0);
            AddUInt16(data, 0);
            foreach (var segment in segments)
            {
                AddUInt16(data, segment.End);
            }

            AddUInt16(data, 0);
            foreach (var segment in segments)
            {
                AddUInt16(data, segment.Start);
            }

            foreach (var segment in segments)
            {
                AddUInt16(data, segment.Delta & 0xFFFF);
            }

            foreach (var segment in segments)
            {
                AddUInt16(data, 0);
            }

            return [.. data];
        }
    }

    private static void AddUInt16(List<byte> data, int value)
    {
        data.Add((byte)(value >> 8));
        data.Add((byte)value);
    }

    private static void AddUInt32(List<byte> data, uint value)
    {
        AddUInt16(data, (int)(value >> 16));
        AddUInt16(data, (int)(value & 0xFFFF));
    }

    private static PdfRectangle Round(PdfRectangle rectangle) => new(Math.Round(rectangle.Left, 6, MidpointRounding.AwayFromZero), Math.Round(rectangle.Bottom, 6, MidpointRounding.AwayFromZero), Math.Round(rectangle.Right, 6, MidpointRounding.AwayFromZero), Math.Round(rectangle.Top, 6, MidpointRounding.AwayFromZero));

    private static PdfPoint Round(PdfPoint point) => new(Math.Round(point.X, 6, MidpointRounding.AwayFromZero), Math.Round(point.Y, 6, MidpointRounding.AwayFromZero));

    /// <summary>Opens a page that shows text with a composite font F1 (a CIDFontType2 that is not embedded, DW 1000).</summary>
    private static PdfDocument OpenComposite(string content, string encoding = "/Encoding /Identity-H", string cidFontEntries = "", (int Number, string Body)? encodingStream = null, (int Number, string Body)? toUnicodeStream = null, string? toUnicode = null, string registry = "Adobe", string ordering = "Identity")
    {
        if (toUnicode is not null)
        {
            toUnicodeStream = (7, HandWrittenPdf.Stream(toUnicode));
        }

        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>")
            .Add(4, "<< /Type /Font /Subtype /Type0 /BaseFont /Custom " + encoding + " /DescendantFonts [8 0 R]" + (toUnicodeStream is not null ? " /ToUnicode 7 0 R" : "") + " >>")
            .Add(5, HandWrittenPdf.Stream(content))
            .Add(8, "<< /Type /Font /Subtype /CIDFontType2 /BaseFont /Custom /CIDSystemInfo << /Registry (" + registry + ") /Ordering (" + ordering + ") /Supplement 0 >> /DW 1000 " + cidFontEntries + " >>");
        if (encodingStream is { } e)
        {
            file.Add(e.Number, e.Body);
        }

        if (toUnicodeStream is { } t)
        {
            file.Add(t.Number, t.Body);
        }

        return PdfDocument.Open(file.ToArray());
    }

    [Fact]
    public void RuledTablesAreExtracted()
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A4);
        var table = new PdfTable(new PdfTableColumn(PdfTableColumnWidth.Fixed(150)), new PdfTableColumn(PdfTableColumnWidth.Fixed(100)), new PdfTableColumn(PdfTableColumnWidth.Fixed(100)));
        table.AddHeaderRow("Description", "Quantity", "Amount");
        table.AddRow("A long description broken into two lines", "1", "10.00");
        table.AddRow("Second", "", "5.00");
        page.CreateContentBuilder().DrawText("Outside", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 12, 50, 800).DrawTable(table, new PdfRectangle(50, 400, 400, 780));
        var file = document.ToByteArray();

        #region Pdf_ExtractTable
        var read = PdfDocument.Open(file);
        var result = PdfTableExtractor.Extract(read.Pages[0], new PdfRectangle(40, 300, 420, 790));
        if (result.Succeeded)
        {
            var amount = result.Table[1, 2];
        }
        #endregion

        Assert.True(result.Succeeded, result.Message);
        var extracted = result.Table;
        Assert.Equal(3, extracted.RowCount);
        Assert.Equal(3, extracted.ColumnCount);
        Assert.Equal(["Description", "Quantity", "Amount"], extracted.Rows[0]);
        Assert.Equal("A long description broken into\ntwo lines", extracted[1, 0]);
        Assert.Equal(["1", "10.00"], extracted.Rows[1].Skip(1));
        Assert.Equal(["Second", "", "5.00"], extracted.Rows[2]);
        Assert.Equal([50.0, 200, 300, 400], extracted.ColumnBoundaries.Select(value => Math.Round(value, 2, MidpointRounding.AwayFromZero)));
        Assert.Null(result.Failure);
    }

    [Theory]
    [InlineData(1, "c")]
    [InlineData(3, "c")]
    [InlineData(3, "v")]
    [InlineData(3, "y")]
    public void TablesWithRoundedCornersAreExtracted(double radius, string curve)
    {
        // A border of 200 x 100 with rounded corners, and the inner rules of a 2 x 2 table
        var (left, bottom, right, top) = (50d, 500d, 250d, 600d);
        var content = string.Create(CultureInfo.InvariantCulture, $"""
            {left + radius} {bottom} m {right - radius} {bottom} l {Curve(right, bottom, right, bottom + radius)}
            {right} {top - radius} l {Curve(right, top, right - radius, top)}
            {left + radius} {top} l {Curve(left, top, left, top - radius)}
            {left} {bottom + radius} l {Curve(left, bottom, left + radius, bottom)} h S
            150 500 m 150 600 l S 50 550 m 250 550 l S
            BT /F1 10 Tf 60 570 Td (A) Tj 100 0 Td (B) Tj -100 -50 Td (C) Tj 100 0 Td (D) Tj ET
            """);

        var page = OpenWithHelvetica(content);
        var result = PdfTableExtractor.Extract(page, new PdfRectangle(40, 490, 260, 610));

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal([["A", "B"], ["C", "D"]], result.Table.Rows);

        // A curve is not a rule: only the sides, the closing segment, which is empty, and the inner rules are
        var rules = PdfPageElements.GetRules(page, maxThickness: 3);
        Assert.HasCount(7, rules);
        Assert.All(rules, rule => Assert.True(rule.X1 == rule.X2 || rule.Y1 == rule.Y2, rule.ToString()));

        string Curve(double cornerX, double cornerY, double x, double y) => curve == "c"
            ? string.Create(CultureInfo.InvariantCulture, $"{cornerX} {cornerY} {cornerX} {cornerY} {x} {y} c")
            : string.Create(CultureInfo.InvariantCulture, $"{cornerX} {cornerY} {x} {y} {curve}");
    }

    [Fact]
    public void TableExtractionTellsWhyItFails()
    {
        var document = new PdfDocument();
        var font = PdfFont.GetStandardFont(PdfStandardFont.Helvetica);

        // A merged cell: the first row spans the two columns
        var merged = new PdfTable(new PdfTableColumn(PdfTableColumnWidth.Fixed(100)), new PdfTableColumn(PdfTableColumnWidth.Fixed(100)));
        merged.AddRow("Title").Cells[0].ColumnSpan = 2;
        merged.AddRow("A", "B");
        var page = document.Pages.Add(PdfSize.A4);
        page.CreateContentBuilder().DrawTable(merged, new PdfRectangle(50, 400, 250, 780));
        var result = PdfTableExtractor.Extract(page, new PdfRectangle(40, 300, 300, 790));
        Assert.Equal(PdfTableExtractionFailureKind.MergedCells, result.Failure);
        Assert.False(result.Succeeded);
        Assert.Contains("merged", result.Message, StringComparison.Ordinal);

        // No rule: text alone
        var text = document.Pages.Add(PdfSize.A4);
        text.CreateContentBuilder().DrawText("A   B", font, 12, 50, 700);
        Assert.Equal(PdfTableExtractionFailureKind.NoGrid, PdfTableExtractor.Extract(text, new PdfRectangle(0, 0, 595, 842)).Failure);

        // Rotated text in a grid
        var rotated = document.Pages.Add(PdfSize.A4);
        rotated.CreateContentBuilder()
            .Rectangle(50, 50, 100, 100).Rectangle(150, 50, 100, 100).Stroke()
            .SaveGraphicsState().Translate(100, 60).Rotate(90).DrawText("Up", font, 12, 0, 0).RestoreGraphicsState();
        Assert.Equal(PdfTableExtractionFailureKind.NonHorizontalText, PdfTableExtractor.Extract(rotated, new PdfRectangle(0, 0, 595, 842)).Failure);

        // A scanned table: an image without text
        using var pixels = new Meziantou.Framework.Imaging.Image<Meziantou.Framework.Imaging.Rgba32>(10, 10);
        var scanned = document.Pages.Add(PdfSize.A4);
        scanned.CreateContentBuilder().DrawImage(PdfImage.FromImage(pixels), 50, 50, 200, 200);
        Assert.Equal(PdfTableExtractionFailureKind.ImageOnly, PdfTableExtractor.Extract(scanned, new PdfRectangle(0, 0, 595, 842)).Failure);
    }

    [Theory]
    [InlineData("20 20 m 30 20 l 90 100 m 100 100 l 20 20 m 20 30 l 100 90 m 100 100 l S", false)]
    [InlineData("20 100 m 100 100 l 20 20 m 20 100 l 100 20 m 100 100 l 20 20 m 50 20 l S", false)]
    [InlineData("20 20 m 100 20 l 20 100 m 100 100 l 20 20 m 20 100 l 100 60 m 100 100 l S", false)]
    [InlineData("20 20 m 60 20 l 60.5 20 m 100 20 l 20 100 m 100 100 l 20 20 m 20 100 l 100 20 m 100 60 l 100 60 m 100 100 l S", true)]
    public void TheOuterBorderOfATableIsRuled(string content, bool succeeded)
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A4);
        page.CreateContentBuilder().DrawText("Text", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 10, 40, 60).AppendRawContent(System.Text.Encoding.ASCII.GetBytes(content));

        var result = PdfTableExtractor.Extract(page, new PdfRectangle(10, 10, 120, 120));

        Assert.Equal(succeeded, result.Succeeded);
        if (succeeded)
        {
            Assert.Equal([["Text"]], result.Table!.Rows);
        }
        else
        {
            Assert.Equal(PdfTableExtractionFailureKind.NoGrid, result.Failure);
            Assert.Contains("outer border", result.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void TablesOfThinFilledRulesAreExtracted()
    {
        // A grid of filled rectangles 0.5 thick, as some generators draw it
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A4);
        var builder = page.CreateContentBuilder();
        foreach (var y in new[] { 100.0, 120, 140 })
        {
            builder.Rectangle(50, y - 0.25, 200, 0.5);
        }

        foreach (var x in new[] { 50.0, 150, 250 })
        {
            builder.Rectangle(x - 0.25, 100, 0.5, 40);
        }

        builder.Fill();
        var font = PdfFont.GetStandardFont(PdfStandardFont.Helvetica);
        builder.DrawText("a", font, 10, 60, 125).DrawText("b", font, 10, 160, 125).DrawText("c", font, 10, 60, 105).DrawText("d", font, 10, 160, 105);

        var result = PdfTableExtractor.Extract(page, new PdfRectangle(0, 0, 595, 842));

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal([["a", "b"], ["c", "d"]], result.Table.Rows);
    }

    private static PdfPage CreateSearchPage(Action<PdfContentBuilder> draw, int rotation = 0)
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A4);
        page.Rotation = rotation;
        draw(page.CreateContentBuilder());
        return PdfDocument.Open(document.ToByteArray()).Pages[0];
    }

    [Fact]
    public void FindText_SpansSeveralFonts()
    {
        var page = CreateSearchPage(builder => builder
            .BeginText()
            .MoveTextPosition(72, 720)
            .SetFont(PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 12)
            .ShowText("Hello ")
            .SetFont(PdfFont.GetStandardFont(PdfStandardFont.TimesBold), 14)
            .ShowText("World")
            .SetFont(PdfFont.GetStandardFont(PdfStandardFont.Courier), 10)
            .ShowText(" again")
            .EndText());

        var match = Assert.Single(page.FindText("lo Wor"));

        Assert.Equal("lo Wor", match.Text);
        Assert.Equal(0, match.PageIndex);
        Assert.Equal(["l", "o", " ", "W", "o", "r"], match.Glyphs.Select(glyph => glyph.Text));
        Assert.Equal(["Helvetica", "Helvetica", "Helvetica", "Times-Bold", "Times-Bold", "Times-Bold"], match.Glyphs.Select(glyph => glyph.FontName));
        var bounds = Assert.Single(match.Bounds);
        Assert.Equal(match.Glyphs[0].Bounds.Left, bounds.Left, 6.0);
        Assert.Equal(match.Glyphs[^1].Bounds.Right, bounds.Right, 6.0);
        Assert.Equal(match.Glyphs[^1].Bounds.Top, bounds.Top, 6.0);
        AssertQuadrilateral(bounds, Assert.Single(match.Quadrilaterals));
        Assert.Single(page.FindText("World again"));
    }

    [Fact]
    public void FindText_SpansTwoLines()
    {
        var font = PdfFont.GetStandardFont(PdfStandardFont.Helvetica);
        var page = CreateSearchPage(builder => builder
            .DrawText("The quick brown", font, 12, 72, 720)
            .DrawText("fox jumps", font, 12, 72, 706));

        var match = Assert.Single(page.FindText("brown fox"));

        Assert.Equal("brown fox", match.Text);
        Assert.HasCount(2, match.Bounds);
        Assert.HasCount(2, match.Quadrilaterals);
        Assert.Equal(720 - 2.4, match.Bounds[0].Bottom, 6.0);
        Assert.Equal(706 - 2.4, match.Bounds[1].Bottom, 6.0);
        Assert.Equal(72, match.Bounds[1].Left, 6.0);
        Assert.Equal(page.FindText("fox").Single().Bounds[0].Right, match.Bounds[1].Right, 6.0);

        // The line break is a space, whatever the white space of the string
        Assert.Single(page.FindText("brown\n  fox"));
        Assert.Empty(page.FindText("brownfox"));
    }

    [Fact]
    public void FindText_JoinsHyphenatedWords()
    {
        var font = PdfFont.GetStandardFont(PdfStandardFont.Helvetica);
        var page = CreateSearchPage(builder => builder
            .DrawText("An exam-", font, 12, 72, 720)
            .DrawText("ple of text", font, 12, 72, 706));

        var match = Assert.Single(page.FindText("example"));

        Assert.Equal("example", match.Text);
        Assert.Equal(["e", "x", "a", "m", "-", "p", "l", "e"], match.Glyphs.Select(glyph => glyph.Text));
        Assert.HasCount(2, match.Bounds);
        Assert.Empty(page.FindText("exam- ple"));

        var options = new PdfTextSearchOptions { JoinHyphenatedWords = false };
        Assert.Empty(page.FindText("example", options));
        Assert.Single(page.FindText("exam- ple", options));
    }

    [Fact]
    public void FindText_IgnoresTheCase()
    {
        var page = CreateSearchPage(builder => builder.DrawText("Hello HELLO hello h\u00C9llo", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 12, 72, 720));

        Assert.Equal(["hello"], page.FindText("hello").Select(match => match.Text));
        Assert.Equal(["Hello", "HELLO", "hello"], page.FindText("hello", new PdfTextSearchOptions { IgnoreCase = true }).Select(match => match.Text));
        Assert.Equal(["h\u00C9llo"], page.FindText("H\u00E9LLO", new PdfTextSearchOptions { IgnoreCase = true }).Select(match => match.Text));
        Assert.Equal(["Hello", "HELLO", "hello", "hEllo"], page.FindText("hello", new PdfTextSearchOptions { IgnoreCase = true, IgnoreDiacritics = true }).Select(match => match.Text));
    }

    [Fact]
    public void FindText_IgnoresTheDiacritics()
    {
        var page = CreateSearchPage(builder => builder.DrawText("R\u00E9sum\u00E9 and resume", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 12, 72, 720));

        Assert.Equal(["resume"], page.FindText("resume").Select(match => match.Text));
        Assert.Equal(["R\u00E9sum\u00E9"], page.FindText("R\u00E9sum\u00E9").Select(match => match.Text));
        var matches = page.FindText("r\u00E9sume", new PdfTextSearchOptions { IgnoreDiacritics = true, IgnoreCase = true }).ToList();
        Assert.Equal(["Resume", "resume"], matches.Select(match => match.Text));
        Assert.Equal(["R", "\u00E9", "s", "u", "m", "\u00E9"], matches[0].Glyphs.Select(glyph => glyph.Text));
    }

    [Fact]
    public void FindText_WholeWord()
    {
        var page = CreateSearchPage(builder => builder.DrawText("cat concatenate cat_2 cat.", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 12, 72, 720));

        Assert.HasCount(4, page.FindText("cat").ToList());
        var matches = page.FindText("cat", new PdfTextSearchOptions { WholeWord = true }).ToList();
        Assert.HasCount(2, matches);
        Assert.Equal(72, matches[0].Bounds[0].Left, 6.0);
    }

    [Fact]
    public void FindText_NoMatch()
    {
        var page = CreateSearchPage(builder => builder.DrawText("Nothing to see", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 12, 72, 720));

        Assert.Empty(page.FindText("secret"));
        Assert.Empty(page.FindText(""));
        Assert.Empty(page.FindText(new Regex("[0-9]+", RegexOptions.None, TimeSpan.FromSeconds(1))));
        Assert.Empty(page.FindText(new Regex("x*", RegexOptions.None, TimeSpan.FromSeconds(1))));
        Assert.Throws<ArgumentNullException>(() => page.FindText((string)null!));
        Assert.Throws<ArgumentNullException>(() => page.FindText((Regex)null!));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FindText_NoMatch_MakesNoObjectPerGlyph(bool isRegex)
    {
        const int Lines = 58;
        var page = OpenWithHelvetica(string.Concat(Enumerable.Range(0, Lines).Select(i => string.Create(CultureInfo.InvariantCulture, $"BT /F1 10 Tf 50 {780 - (i * 12)} Td (The quick brown fox jumps over the lazy dog and runs away from the {i} hungry wolves of it) Tj ET\n"))));
        Assert.HasCount(Lines, Find("hungry"));
        Assert.Empty(Find("absent"));

        // The arrays the glyphs are read into come from a pool, which can be empty: the smallest of a few measures is kept.
        // Most of the bytes are values that the code that is not optimized yet boxes: 130 KB are left once it is, and an
        // object per glyph and per word adds more than 1 MB in both cases
        var allocated = long.MaxValue;
        for (var i = 0; i < 10; i++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            Assert.Empty(Find("absent"));
            allocated = Math.Min(allocated, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        Assert.True(allocated < 1_600_000, $"The search allocates {allocated} bytes");

        List<PdfTextMatch> Find(string text) => [.. isRegex ? page.FindText(new Regex(text, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(10))) : page.FindText(text)];
    }

    [Fact]
    public void FindText_RegexGroups()
    {
        var font = PdfFont.GetStandardFont(PdfStandardFont.Helvetica);
        var page = CreateSearchPage(builder => builder
            .DrawText("Name: John Smith, Phone: 555-1234", font, 12, 72, 720)
            .DrawText("Phone: 555-9876", font, 12, 72, 700));
        var pattern = new Regex(@"Phone: (?<number>\d{3}-\d{4})", RegexOptions.None, TimeSpan.FromSeconds(1));

        var matches = page.FindText(pattern).ToList();

        Assert.Equal(["Phone: 555-1234", "Phone: 555-9876"], matches.Select(match => match.Text));
        Assert.Equal("555-1234", matches[0].RegexMatch!.Groups["number"].Value);
        var number = matches[0].GetGroup("number")!;
        Assert.Equal("555-1234", number.Text);
        Assert.Equal(["5", "5", "5", "-", "1", "2", "3", "4"], number.Glyphs.Select(glyph => glyph.Text));
        Assert.True(number.Bounds[0].Left > matches[0].Bounds[0].Left);
        Assert.Equal(matches[0].Bounds[0].Right, number.Bounds[0].Right, 6.0);
        Assert.Equal("555-9876", matches[1].GetGroup(1)!.Text);
        Assert.Null(matches[0].GetGroup(2));
        Assert.Null(matches[0].GetGroup("missing"));
        Assert.Null(page.FindText("Phone").First().GetGroup(0));
    }

    [Fact]
    public void FindText_RotatedText()
    {
        var page = CreateSearchPage(builder => builder
            .SaveGraphicsState()
            .Translate(100, 100)
            .Rotate(30)
            .DrawText("A rotated secret line", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 20, 0, 0)
            .RestoreGraphicsState());

        var match = Assert.Single(page.FindText("secret"));
        var quadrilateral = Assert.Single(match.Quadrilaterals);
        var glyphs = match.Glyphs;

        // The bottom side is parallel to the baseline and as long as the advances of the glyphs
        var dx = quadrilateral.BottomRight.X - quadrilateral.BottomLeft.X;
        var dy = quadrilateral.BottomRight.Y - quadrilateral.BottomLeft.Y;
        Assert.Equal(30, glyphs[0].Angle, 0.0001);
        Assert.Equal(glyphs[0].Angle, Math.Atan2(dy, dx) * 180 / Math.PI, 0.0001);
        var advance = Math.Sqrt(Math.Pow(glyphs[^1].End.X - glyphs[0].Origin.X, 2) + Math.Pow(glyphs[^1].End.Y - glyphs[0].Origin.Y, 2));
        Assert.Equal(advance, Math.Sqrt((dx * dx) + (dy * dy)), 0.0001);
        var height = Math.Sqrt(Math.Pow(quadrilateral.TopLeft.X - quadrilateral.BottomLeft.X, 2) + Math.Pow(quadrilateral.TopLeft.Y - quadrilateral.BottomLeft.Y, 2));
        Assert.Equal(20, height, 0.0001);

        // The corner at the start of the descent is the origin of the first glyph moved down by the descent (0.2 of the font size)
        var (sin, cos) = Math.SinCos(Math.PI / 6);
        Assert.Equal(glyphs[0].Origin.X + (4 * sin), quadrilateral.BottomLeft.X, 0.0001);
        Assert.Equal(glyphs[0].Origin.Y - (4 * cos), quadrilateral.BottomLeft.Y, 0.0001);
        Assert.Equal(match.Bounds[0].Left, quadrilateral.Bounds.Left, 0.0001);
        Assert.Equal(match.Bounds[0].Top, quadrilateral.Bounds.Top, 0.0001);
    }

    [Fact]
    public void FindText_RotatedPage()
    {
        // The coordinates are those of the page before its rotation
        var font = PdfFont.GetStandardFont(PdfStandardFont.Helvetica);
        var page = CreateSearchPage(builder => builder.DrawText("Turned page", font, 12, 72, 720), rotation: 90);
        var vertical = CreateSearchPage(builder => builder.SaveGraphicsState().Transform(new PdfMatrix(0, 1, -1, 0, 300, 300)).DrawText("Upward text", font, 12, 0, 0).RestoreGraphicsState());

        var match = Assert.Single(page.FindText("page"));
        Assert.Equal(90, page.Rotation);
        Assert.Equal(717.6, match.Bounds[0].Bottom, 0.000001);
        AssertQuadrilateral(match.Bounds[0], match.Quadrilaterals[0]);

        var upward = Assert.Single(vertical.FindText("text"));
        Assert.Equal(90, upward.Glyphs[0].Angle, 0.000001);
        AssertQuadrilateral(upward.Bounds[0], upward.Quadrilaterals[0]);
        Assert.True(upward.Bounds[0].Height > upward.Bounds[0].Width);
    }

    [Fact]
    public void FindText_ExpandsTheLigatures()
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>")
            .Add(4, "<< /Type /Font /Subtype /Type1 /BaseFont /Times-Roman /Encoding << /Differences [1 /fi] >> >>")
            .Add(5, HandWrittenPdf.Stream("BT /F1 12 Tf 72 720 Td (of\\001ce) Tj ET"));
        var page = PdfDocument.Open(file.ToArray()).Pages[0];

        var match = Assert.Single(page.FindText("ffi"));

        Assert.Equal(["f", "fi"], match.Glyphs.Select(glyph => glyph.Text));
        Assert.Empty(page.FindText("ffi", new PdfTextSearchOptions { ExpandLigatures = false }));
    }

    [Fact]
    public void FindText_InTheDocument()
    {
        var document = new PdfDocument();
        var font = PdfFont.GetStandardFont(PdfStandardFont.Helvetica);
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("Revenue grew", font, 12, 50, 800);
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("Nothing here", font, 12, 50, 800);
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("revenue by region, revenue", font, 12, 50, 800);

        var matches = document.FindText("revenue", new PdfTextSearchOptions { IgnoreCase = true }).ToList();

        Assert.Equal([0, 2, 2], matches.Select(match => match.PageIndex));
        Assert.Same(document.Pages[2], matches[1].Page);
        Assert.Equal(["Revenue", "revenue", "revenue"], matches.Select(match => match.Text));
        Assert.Equal([2], document.FindText(new Regex("region", RegexOptions.None, TimeSpan.FromSeconds(1))).Select(match => match.PageIndex));
        Assert.Equal(2, document.Pages[2].FindText("revenue").First().PageIndex);
    }

    private static void AssertQuadrilateral(PdfRectangle expected, PdfQuadrilateral quadrilateral)
    {
        var bounds = quadrilateral.Bounds;
        Assert.Equal(expected.Left, bounds.Left, 0.000001);
        Assert.Equal(expected.Bottom, bounds.Bottom, 0.000001);
        Assert.Equal(expected.Right, bounds.Right, 0.000001);
        Assert.Equal(expected.Top, bounds.Top, 0.000001);
    }
}
