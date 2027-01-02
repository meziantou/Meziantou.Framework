using System.Buffers.Binary;
using System.Globalization;
using Meziantou.Framework.Fonts;
using Meziantou.Framework.Imaging.CorpusGenerator.Common;
using Meziantou.Framework.Pdf.Fonts;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Rendering;
using Meziantou.Framework.Pdf.TestHarness;

namespace Meziantou.Framework.Pdf.Tests;

public sealed class PdfFontTests
{
    [Fact]
    public void StandardFontMetrics()
    {
        var helvetica = PdfFont.GetStandardFont(PdfStandardFont.Helvetica);

        // The widths of H, e, l, l, o in Helvetica.afm: 722 + 556 + 222 + 222 + 556
        Assert.Equal(22.78, helvetica.GetTextWidth("Hello", 10), 10);
        Assert.Equal("Helvetica", helvetica.PostScriptName);
        Assert.Equal(718, helvetica.Ascent);
        Assert.Equal(-207, helvetica.Descent);
        Assert.Equal(718, helvetica.CapHeight);
    }

    [Fact]
    public void CourierIsMonospaced()
    {
        var courier = PdfFont.GetStandardFont(PdfStandardFont.Courier);

        Assert.Equal(courier.GetTextWidth("iiii", 12), courier.GetTextWidth("WWWW", 12));
        Assert.Equal(4 * 600 * 12 / 1000.0, courier.GetTextWidth("WWWW", 12), 10);
    }

    [Theory]
    [InlineData(PdfStandardFont.TimesRoman, "Times-Roman")]
    [InlineData(PdfStandardFont.TimesBold, "Times-Bold")]
    [InlineData(PdfStandardFont.TimesItalic, "Times-Italic")]
    [InlineData(PdfStandardFont.TimesBoldItalic, "Times-BoldItalic")]
    [InlineData(PdfStandardFont.Helvetica, "Helvetica")]
    [InlineData(PdfStandardFont.HelveticaBold, "Helvetica-Bold")]
    [InlineData(PdfStandardFont.HelveticaOblique, "Helvetica-Oblique")]
    [InlineData(PdfStandardFont.HelveticaBoldOblique, "Helvetica-BoldOblique")]
    [InlineData(PdfStandardFont.Courier, "Courier")]
    [InlineData(PdfStandardFont.CourierBold, "Courier-Bold")]
    [InlineData(PdfStandardFont.CourierOblique, "Courier-Oblique")]
    [InlineData(PdfStandardFont.CourierBoldOblique, "Courier-BoldOblique")]
    [InlineData(PdfStandardFont.Symbol, "Symbol")]
    [InlineData(PdfStandardFont.ZapfDingbats, "ZapfDingbats")]
    public void EveryStandardFontHasItsMetrics(PdfStandardFont font, string name)
    {
        var pdfFont = PdfFont.GetStandardFont(font);

        Assert.Equal(name, pdfFont.PostScriptName);
        Assert.True(pdfFont.Ascent > 0);
        Assert.True(pdfFont.Descent < 0);
    }

    [Fact]
    public void LatinFontsEncodeWinAnsi()
    {
        var times = PdfFont.GetStandardFont(PdfStandardFont.TimesRoman);

        Assert.True(times.CanEncode("Caf\u00E9 \u20AC \u0152uvre \u2014 \u201Cquoted\u201D \u00A0\u00AD"));
        Assert.False(times.CanEncode("\u4E2D"));
        Assert.False(times.CanEncode("\u0100"));
        Assert.Equal([0x43, 0x80, 0x97, 0xA0], times.Encode("C\u20AC\u2014\u00A0"));
        Assert.Throws<ArgumentException>(() => times.Encode("\u4E2D"));
        Assert.Throws<ArgumentException>(() => times.Encode("A\U0001F600"));
        Assert.Throws<ArgumentException>(() => times.GetTextWidth("A\u4E2D", 10));
    }

    [Theory]
    [InlineData(10)]
    [InlineData(256)]
    [InlineData(257)]
    [InlineData(5000)]
    public void StandardFontTextIsWrittenWithoutIntermediateBuffers(int length)
    {
        // Short texts are encoded on the stack, long ones in a rented buffer: both give the same content
        var text = string.Concat(Enumerable.Repeat("Caf\u00E9 ", length / 5 + 1))[..length];
        var font = PdfFont.GetStandardFont(PdfStandardFont.Helvetica);
        var document = new PdfDocument();
        document.Pages.Add(new PdfSize(14_000, 800)).CreateContentBuilder().DrawText(text, font, 2, 0, 400);

        Assert.Equal(text, PdfDocument.Open(document.ToByteArray()).Pages[0].ExtractText());
        Assert.Throws<ArgumentException>(() => document.Pages[0].CreateContentBuilder().DrawText(new string('a', length) + "\u4E2D", font, 10, 0, 0));
    }

    [Fact]
    public void EmbeddedFontReusesTheShapingOfATextMeasuredBefore()
    {
        var font = (EmbeddedPdfFont)PdfFont.Load(RepositoryPaths.Fonts / "noto-sans/NotoSans-Regular.subset.ttf");

        var first = font.Shape("Office");
        var width = font.GetTextWidth("Office", 12);

        Assert.Same(first, font.Shape("Office"));
        Assert.Equal(width, font.GetTextWidth("Office", 12));
        Assert.NotSame(first, font.Shape("Offices"));
        Assert.Throws<ArgumentException>(() => font.Shape("\u4E2D"));
        Assert.Throws<ArgumentException>(() => font.Shape("\u4E2D"));

        // Long texts are not kept
        var text = new string('a', 300);
        Assert.NotSame(font.Shape(text), font.Shape(text));
    }

    [Theory]
    [InlineData("noto-sans/NotoSans-Regular.subset.ttf", "Office AVATAR été “fine” — 1€")]
    [InlineData("noto-sans-cjk/NotoSansCJKjp-Regular.subset.otf", "日本語のテキスト。")]
    [InlineData("noto-naskh-arabic/NotoNaskhArabic-Regular.subset.ttf", "مرحبا 123")]
    public void EmbeddedFontMeasuresAndShapesTheSameFromSeveralThreads(string fontPath, string sample)
    {
        // Every part of the sample, more short texts than the font keeps (it clears its caches, and the second pass
        // measures again the texts it dropped), a text too long to be kept, and one too long for the font to keep the
        // buffer that shaped it
        var texts = new List<string>();
        for (var start = 0; start < sample.Length; start++)
        {
            for (var end = start; end <= sample.Length; end++)
            {
                texts.Add(sample[start..end]);
            }
        }

        var characters = sample.Distinct().ToArray();
        texts.AddRange((from a in characters from b in characters from c in characters select string.Concat(a, b, c)).Take(600));
        Assert.HasCountGreaterThan(512, texts.Distinct(StringComparer.Ordinal));

        texts.Add(string.Concat(Enumerable.Repeat(sample, 20)));
        texts.Add(string.Concat(Enumerable.Repeat(sample, 500)));

        var reference = (EmbeddedPdfFont)PdfFont.Load(RepositoryPaths.Fonts / fontPath);
        var expected = texts.Select(text => (Width: reference.GetTextWidth(text, 10), Shape: reference.Shape(text))).ToArray();

        const int ThreadCount = 8;
        var font = (EmbeddedPdfFont)PdfFont.Load(RepositoryPaths.Fonts / fontPath);
        var results = new (double Width, ShapedText Shape)[ThreadCount][];
        var errors = new Exception?[ThreadCount];
        using var barrier = new Barrier(ThreadCount);
        var threads = new Thread[ThreadCount];
        for (var i = 0; i < ThreadCount; i++)
        {
            var index = i;
            threads[i] = new Thread(() =>
            {
                try
                {
                    // Each thread measures the texts in another order, twice: measured, then kept
                    var result = new (double Width, ShapedText Shape)[texts.Count];
                    barrier.SignalAndWait();
                    for (var pass = 0; pass < 2; pass++)
                    {
                        for (var j = 0; j < texts.Count; j++)
                        {
                            var textIndex = (j + (index * texts.Count / ThreadCount)) % texts.Count;
                            result[textIndex] = (font.GetTextWidth(texts[textIndex], 10), font.Shape(texts[textIndex]));
                        }
                    }

                    results[index] = result;
                }
                catch (Exception ex)
                {
                    errors[index] = ex;
                }
            });
            threads[i].Start();
        }

        foreach (var thread in threads)
        {
            thread.Join();
        }

        Assert.All(errors, error => Assert.Null(error));
        var scale = 1000d / font.Face.UnitsPerEm;
        foreach (var result in results)
        {
            for (var i = 0; i < texts.Count; i++)
            {
                Assert.Equal(expected[i].Width, result[i].Width);
                Assert.Equal(expected[i].Shape.Glyphs, result[i].Shape.Glyphs);
                Assert.Equal(expected[i].Shape.TrailingAdjustment, result[i].Shape.TrailingAdjustment);
                Assert.Equal(expected[i].Shape.Mappings, result[i].Shape.Mappings);
                Assert.Equal(expected[i].Shape.NeedsActualText, result[i].Shape.NeedsActualText);
                foreach (var glyph in result[i].Shape.Glyphs)
                {
                    Assert.Equal(Math.Round(Math.Max(0, font.Face.GetAdvanceWidth(glyph.Glyph)) * scale, 3, MidpointRounding.AwayFromZero), font.GetWidth(glyph.Glyph));
                }
            }
        }
    }

    [Fact]
    public void EmbeddedFontThrowsForAMissingGlyphEveryTime()
    {
        var font = (EmbeddedPdfFont)PdfFont.Load(RepositoryPaths.Fonts / "noto-sans/NotoSans-Regular.subset.ttf");
        var width = font.GetTextWidth("A", 10);

        // The error is not kept: a short text (whose width is kept) and a long one
        foreach (var text in (string[])["A中", new string('A', 300) + "中"])
        {
            for (var i = 0; i < 3; i++)
            {
                var error = Assert.Throws<ArgumentException>(() => font.GetTextWidth(text, 10));
                Assert.Contains("U+4E2D", error.Message, StringComparison.Ordinal);
                Assert.Throws<ArgumentException>(() => font.Shape(text));
            }
        }

        Assert.Equal(width, font.GetTextWidth("A", 10));

        // A glyph the font does not have has no width
        Assert.Equal(0, font.GetWidth(font.Face.GlyphCount));
        Assert.Equal(0, font.GetWidth(-1));
        Assert.Equal(0, font.GetWidth(int.MaxValue));
    }

    [Fact]
    public void SymbolFontsUseTheirOwnEncoding()
    {
        var symbol = PdfFont.GetStandardFont(PdfStandardFont.Symbol);
        var dingbats = PdfFont.GetStandardFont(PdfStandardFont.ZapfDingbats);

        Assert.Equal([0x61, 0x62], symbol.Encode("\u03B1\u03B2"));
        Assert.False(symbol.CanEncode("A\u4E2D"));
        Assert.Equal([0x21], dingbats.Encode("\u2701"));
    }

    [Fact]
    public void Encodings()
    {
        Assert.Equal("quoteright", FontEncodings.Standard[39]);
        Assert.Equal("quotesingle", FontEncodings.WinAnsi[39]);
        Assert.Equal("Euro", FontEncodings.WinAnsi[0x80]);
        Assert.Equal("Adieresis", FontEncodings.MacRoman[0x80]);
        Assert.Equal("alpha", FontEncodings.Symbol[0x61]);
        Assert.Null(FontEncodings.Standard[0x80]);

        // The unused codes of WinAnsiEncoding show the bullet when a text is read; a text is written with the code of the bullet
        Assert.Null(FontEncodings.WinAnsi[0x81]);
        Assert.Equal("bullet", FontEncodings.GetByName("WinAnsiEncoding", isTrueType: false)![0x81]);
        Assert.Null(FontEncodings.GetByName("WinAnsiEncoding", isTrueType: false)![0x1F]);
        Assert.Equal([0x95], PdfFont.GetStandardFont(PdfStandardFont.Helvetica).Encode("\u2022"));

        // The characters of MacExpertEncoding: the 165 characters of the expert character set
        var expert = FontEncodings.GetByName("MacExpertEncoding", isTrueType: false)!;
        Assert.Equal(165, expert.Count(name => name is not null));
        Assert.HasCount(165, expert.Where(name => name is not null).Distinct(StringComparer.Ordinal));
        Assert.Equal("Ringsmall", expert[0xFB]);
        Assert.Equal("zerosuperior", expert[0xE2]);
        Assert.Null(FontEncodings.GetByName("Unknown", isTrueType: false));
    }

    [Theory]
    [InlineData("Arial", "Helvetica")]
    [InlineData("Arial,Bold", "Helvetica-Bold")]
    [InlineData("ABCDEF+Helvetica", "Helvetica")]
    [InlineData("TimesNewRomanPSMT", "Times-Roman")]
    [InlineData("CourierNew,BoldItalic", "Courier-BoldOblique")]
    [InlineData("Unknown", null)]
    public void StandardFontAliases(string baseFont, string? expected) => Assert.Equal(expected, Fonts.StandardFontMetrics.GetStandardName(baseFont));

    [Theory]
    [InlineData("noto-sans/NotoSans-Regular.subset.ttf", "Office AVATAR \u00E9t\u00E9 \u201Cfine\u201D \u2014 1\u20AC")]
    [InlineData("noto-sans-cff/NotoSans-Regular.subset.otf", "Office AVATAR \u00E9t\u00E9 \u201Cfine\u201D \u2014 1\u20AC")]
    [InlineData("noto-sans-cjk/NotoSansCJKjp-Regular.subset.otf", "\u65E5\u672C\u8A9E\u306E\u30C6\u30AD\u30B9\u30C8\u3002")]
    [InlineData("noto-naskh-arabic/NotoNaskhArabic-Regular.subset.ttf", "\u0645\u0631\u062D\u0628\u0627 123")]
    [InlineData("noto-sans-devanagari/NotoSansDevanagari-Regular.ttf", "\u0928\u092E\u0938\u094D\u0924\u0947 \u0915\u093F\u0924\u093E\u092C")]
    public void EmbeddedFontTextCanBeExtracted(string fontPath, string text)
    {
        var font = PdfFont.Load(RepositoryPaths.Fonts / fontPath);
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText(text, font, 12, 50, 800);

        var reopened = PdfDocument.Open(document.ToByteArray());

        Assert.Equal(text, reopened.Pages[0].ExtractText());
    }

    [Theory]
    [InlineData("noto-sans/NotoSans-Regular.subset.ttf")]
    [InlineData("noto-sans-cff/NotoSans-Regular.subset.otf")]
    public void DocumentsBeingBuiltAreRenderedAndReadWithTheirEmbeddedFonts(string fontPath)
    {
        // The fonts are written when the document is saved; a page of a document that is being built is drawn and read as it will be saved
        var font = PdfFont.Load(RepositoryPaths.Fonts / fontPath);
        var document = new PdfDocument();
        var page = document.Pages.Add(new PdfSize(200, 60));
        page.CreateContentBuilder().DrawText("MMMM xx", font, 20, 10, 30);
        AssertSameAsSaved();

        // Text added after a first rendering adds its glyphs to the font
        page.CreateContentBuilder().DrawText("Office", font, 20, 10, 55);
        AssertSameAsSaved();

        // The page is read and drawn before the document is saved, which writes the fonts
        void AssertSameAsSaved()
        {
            var text = page.ExtractText();
            using var built = page.Render(new PdfRenderOptions { Dpi = 72 });
            var reopened = PdfDocument.Open(document.ToByteArray());
            Assert.Equal(reopened.Pages[0].ExtractText(), text);
            using var saved = reopened.Pages[0].Render(new PdfRenderOptions { Dpi = 72 });
            for (var y = 0; y < saved.Height; y++)
            {
                for (var x = 0; x < saved.Width; x++)
                {
                    Assert.Equal(saved.Frames[0][x, y], built.Frames[0][x, y]);
                }
            }
        }
    }

    [Theory]
    [InlineData("noto-sans/NotoSans-Regular.subset.ttf", "CIDFontType2", "FontFile2")]
    [InlineData("noto-sans-cff/NotoSans-Regular.subset.otf", "CIDFontType0", "FontFile3")]
    [InlineData("noto-sans-cjk/NotoSansCJKjp-Regular.subset.otf", "CIDFontType0", "FontFile3")]
    public void EmbeddedFontObjects(string fontPath, string cidFontType, string fontFileKey)
    {
        var font = PdfFont.Load(RepositoryPaths.Fonts / fontPath);
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("Hi!", font, 12, 50, 800);

        var reopened = PdfDocument.Open(document.ToByteArray());
        var type0 = reopened.Pages[0].Resources!.Get<PdfDictionary>(PdfNames.Font)!.Get<PdfDictionary>(PdfName.Create("F1"))!;
        var cidFont = Assert.IsType<PdfDictionary>(type0.Get<PdfArray>(PdfNames.DescendantFonts)!.GetResolved(0));
        var descriptor = cidFont.Get<PdfDictionary>(PdfNames.FontDescriptor)!;

        Assert.Equal(PdfNames.Type0, type0.GetName(PdfNames.Subtype));
        Assert.Equal(PdfNames.IdentityH, type0.GetName(PdfNames.Encoding));
        Assert.Matches("^[A-Z]{6}\\+" + font.PostScriptName + "$", type0.GetName(PdfNames.BaseFont)!.Value);
        Assert.Equal(type0.GetName(PdfNames.BaseFont), descriptor.GetName(PdfNames.FontName));
        Assert.Equal(cidFontType, cidFont.GetName(PdfNames.Subtype)!.Value);
        Assert.NotNull(type0.Get<PdfStream>(PdfNames.ToUnicode));
        Assert.NotEmpty(descriptor.Get<PdfStream>(PdfName.Create(fontFileKey))!.GetDecodedData());
    }

    [Fact]
    public void EmbeddedFontIsShaped()
    {
        var font = PdfFont.Load(RepositoryPaths.Fonts / "noto-sans/NotoSans-Regular.subset.ttf");
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("fi AV", font, 10, 0, 0);

        var content = System.Text.Encoding.Latin1.GetString(PdfDocument.Open(document.ToByteArray()).Pages[0].GetContentData());

        // The ligature is one glyph, and the kerning of AV is a number of the TJ array: four codes for the five characters
        Assert.Matches("^BT\n/F1 10 Tf\n0 0 Td\n\\[<[0-9A-F]{12}>-?[0-9.]+<[0-9A-F]{4}>\\] TJ\nET\n$", content);
        Assert.True(font.GetTextWidth("AV", 10) < font.GetTextWidth("A", 10) + font.GetTextWidth("V", 10));
    }

    [Fact]
    public void EmbeddedFontWithoutTheGlyph()
    {
        var font = PdfFont.Load(RepositoryPaths.Fonts / "noto-sans/NotoSans-Regular.subset.ttf");
        var document = new PdfDocument();
        var builder = document.Pages.Add(PdfSize.A4).CreateContentBuilder();

        Assert.True(font.CanEncode("Caf\u00E9\u200D"));
        Assert.False(font.CanEncode("\u4E2D"));
        Assert.Throws<ArgumentException>(() => builder.DrawText("A\u4E2D", font, 12, 0, 0));
        Assert.Empty(document.Pages[0].GetContentData());
    }

    [Fact]
    public void EmbeddedFontSubsetGrowsWithTheText()
    {
        var font = PdfFont.Load(RepositoryPaths.Fonts / "noto-sans/NotoSans-Regular.subset.ttf");
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A4);
        page.CreateContentBuilder().DrawText("A", font, 12, 50, 800);
        var first = document.ToByteArray();
        page.CreateContentBuilder().DrawText("B", font, 12, 50, 700);

        var second = PdfDocument.Open(document.ToByteArray());

        Assert.Equal("A", PdfDocument.Open(first).Pages[0].ExtractText());
        Assert.Equal("A\nB", second.Pages[0].ExtractText());
        Assert.Single(second.Pages[0].Resources!.Get<PdfDictionary>(PdfNames.Font)!);
    }

    [Fact]
    public void EmbeddedFontsAreNotSharedBetweenDocuments()
    {
        var font = PdfFont.Load(RepositoryPaths.Fonts / "noto-sans/NotoSans-Regular.subset.ttf");
        var first = new PdfDocument();
        first.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("One", font, 12, 50, 800);
        var second = new PdfDocument();
        second.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("Two", font, 12, 50, 800);

        Assert.Equal("One", PdfDocument.Open(first.ToByteArray()).Pages[0].ExtractText());
        Assert.Equal("Two", PdfDocument.Open(second.ToByteArray()).Pages[0].ExtractText());
    }

    [Fact]
    public void EmbeddedFontInTextArrays()
    {
        var font = PdfFont.Load(RepositoryPaths.Fonts / "noto-sans/NotoSans-Regular.subset.ttf");
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4).CreateContentBuilder()
            .BeginText()
            .SetFont(font, 12)
            .SetTextLeading(14)
            .MoveTextPosition(50, 800)
            .ShowText(["Ke", 80, "rning"])
            .ShowTextOnNextLine("Next")
            .EndText();

        Assert.Equal("Kerning\nNext", PdfDocument.Open(document.ToByteArray()).Pages[0].ExtractText());
    }

    [Fact]
    public void ReplacementTextOfMarkedContent()
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Resources << /Font << /F1 4 0 R >> /Properties << /P0 << /ActualText (named) >> >> >> /Contents 5 0 R >>")
            .Add(4, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")
            .Add(5, HandWrittenPdf.Stream("BT /F1 12 Tf 72 720 Td /Span << /ActualText (Replaced) >> BDC (xyz) Tj EMC ( and ) Tj /Span /P0 BDC (abc) Tj EMC ET"));

        Assert.Equal("Replaced and named", PdfDocument.Open(file.ToArray()).Pages[0].ExtractText());
    }

    [Theory]
    [InlineData("noto-sans/NotoSans-Regular.subset.ttf")]
    [InlineData("noto-sans-cff/NotoSans-Regular.subset.otf")]
    [InlineData("noto-sans-cjk/NotoSansCJKjp-Regular.subset.otf")]
    public void SubsetKeepsTheOutlinesOfTheGlyphs(string fontPath)
    {
        var face = LoadFace(fontPath);
        int[] kept = [.. new[] { face.MapCodePoint('A'), face.MapCodePoint(0xE9), face.MapCodePoint(0x672C) }.Where(glyph => glyph != 0)];
        var removed = face.MapCodePoint('Z');

        // The subset has the tables a PDF reader uses: the other tables of the font are added to read it as a font
        var tables = new SortedDictionary<uint, byte[]>();
        foreach (var tag in face.TableTags)
        {
            Assert.True(face.TryGetTable(tag, out var table));
            tables[tag] = table.ToArray();
        }

        if (face.Outlines == FontOutlineKind.TrueType)
        {
            var program = FontSubsetter.SubsetTrueType(face, kept);
            var count = BinaryPrimitives.ReadUInt16BigEndian(program.AsSpan(4));
            for (var i = 0; i < count; i++)
            {
                var record = program.AsSpan(12 + (i * 16));
                tables[BinaryPrimitives.ReadUInt32BigEndian(record)] = program.AsSpan((int)BinaryPrimitives.ReadUInt32BigEndian(record[8..]), (int)BinaryPrimitives.ReadUInt32BigEndian(record[12..])).ToArray();
            }
        }
        else
        {
            tables[FontTags.Cff] = FontSubsetter.SubsetCff(face, kept, "ABCDEF+Subset");
        }

        var subset = FontSubsetter.WriteSfnt(face.Outlines == FontOutlineKind.TrueType ? 0x00010000u : FontTags.OpenTypeCff, tables);

        var subsetFace = Assert.Single(FontLoader.Load(subset, face.Data.Environment));
        using var scratch = new GlyphScratch(face.Data.Environment.CreateAllocator("test"));

        Assert.Equal(face.GlyphCount, subsetFace.GlyphCount);
        Assert.Equal(face.Outlines, subsetFace.Outlines);
        foreach (var glyph in FontSubsetter.GetClosure(face, kept))
        {
            Assert.Equal(face.GetAdvanceWidth(glyph), subsetFace.GetAdvanceWidth(glyph));
            Assert.Equal(face.TryGetGlyphBounds(glyph, scratch, out var expected), subsetFace.TryGetGlyphBounds(glyph, scratch, out var actual));
            Assert.Equal(expected, actual);
        }

        Assert.True(face.TryGetGlyphBounds(removed, scratch, out _));
        Assert.False(subsetFace.TryGetGlyphBounds(removed, scratch, out _));
    }

    [Theory]
    [InlineData("noto-sans-variable/NotoSans-Variable.subset.ttf", 0)]
    [InlineData("noto-sans-variable/NotoSans-Variable.subset.ttf", 1)]
    [InlineData("text-rendering-tests/TestGVAR-Composite-0.ttf", 1)]
    [InlineData("text-rendering-tests/TestGVARFour.ttf", 0)]
    [InlineData("text-rendering-tests/TestGVARNine.ttf", 1)]
    [InlineData("synthetic/variable.ttf", 1)]
    [InlineData("synthetic/variable.axes.ttf", 1)]
    [InlineData("synthetic/variable.phantom.ttf", 1)]
    [InlineData("synthetic/variable-charstrings.otf", 1)]
    [InlineData("noto-sans-cjk-variable/NotoSansCJKjp-Variable.subset.otf", -1)]
    [InlineData("noto-sans-cjk-variable/NotoSansCJKjp-Variable.subset.otf", 0)]
    [InlineData("noto-sans-cjk-variable/NotoSansCJKjp-Variable.subset.otf", 1)]
    [InlineData("text-rendering-tests/AdobeVFPrototype-Subset.otf", 1)]
    public void SubsetOfAnInstanceHasTheOutlinesOfTheInstance(string fontPath, double position)
    {
        var root = LoadFace(fontPath);
        Assert.NotEmpty(root.Axes.ToArray());
        var coordinates = new int[root.Axes.Length];
        for (var i = 0; i < coordinates.Length; i++)
        {
            // -1 is the default instance, 0 and 1 are near the ends of the axes
            var axis = root.Axes[i];
            coordinates[i] = position < 0 ? axis.Default : (int)(axis.Minimum + ((axis.Maximum - (double)axis.Minimum) * (0.1 + (0.8 * position))));
        }

        var face = root.WithCoordinates(coordinates);
        Assert.Equal(position >= 0, face.Instance is not null);
        var glyphs = Enumerable.Range(0, Math.Min(face.GlyphCount, 300)).ToArray();
        var isTrueType = face.Outlines is FontOutlineKind.TrueType;
        var tables = new SortedDictionary<uint, byte[]>();
        foreach (var tag in new[] { FontTags.Cmap, FontTags.Head, FontTags.Hhea, FontTags.Maxp, FontTags.Hmtx, FontTags.Os2, FontTags.Name, FontTags.Post })
        {
            if (root.TryGetTable(tag, out var table))
            {
                tables[tag] = table.ToArray();
            }
        }

        if (isTrueType)
        {
            var program = FontSubsetter.SubsetTrueType(face, glyphs);
            for (var i = 0; i < BinaryPrimitives.ReadUInt16BigEndian(program.AsSpan(4)); i++)
            {
                var record = program.AsSpan(12 + (i * 16));
                tables[BinaryPrimitives.ReadUInt32BigEndian(record)] = program.AsSpan((int)BinaryPrimitives.ReadUInt32BigEndian(record[8..]), (int)BinaryPrimitives.ReadUInt32BigEndian(record[12..])).ToArray();
            }
        }
        else
        {
            tables[FontTags.Cff] = FontSubsetter.SubsetCff(face, glyphs, "ABCDEF+Subset");
        }

        Assert.DoesNotContain(FontTags.Gvar, tables.Keys);
        Assert.DoesNotContain(FontTags.Fvar, tables.Keys);
        var subset = Assert.Single(FontLoader.Load(FontSubsetter.WriteSfnt(isTrueType ? 0x00010000u : FontTags.OpenTypeCff, tables), root.Data.Environment));

        // A point is rounded to a font unit, and an on-curve point that is implied is the middle of two rounded points
        var tolerance = isTrueType ? 0.5 : 1.0 / 65536;
        var outlines = 0;
        foreach (var glyph in glyphs)
        {
            if (isTrueType)
            {
                Assert.Equal(face.GetAdvanceWidth(glyph), subset.GetAdvanceWidth(glyph));
            }

            var expected = Decode(face, glyph);
            var actual = Decode(subset, glyph);
            Assert.Equal(expected.Operators, actual.Operators);
            outlines += expected.Operators.Length > 0 ? 1 : 0;
            for (var i = 0; i < expected.Coordinates.Count; i++)
            {
                Assert.InRange(actual.Coordinates[i] - expected.Coordinates[i], -tolerance - 1e-9, tolerance + 1e-9);
            }
        }

        Assert.True(outlines > 0);

        static (string Operators, List<double> Coordinates) Decode(FontFace face, int glyph)
        {
            var sink = new OutlineRecorder();
            using var scratch = new GlyphScratch(face.Data.Environment.CreateAllocator("test"));
            var budget = new GlyphBudget(face.Data.Limits);
            face.DecodeOutline(glyph, sink, scratch, ref budget);
            return (sink.Operators.ToString(), sink.Coordinates);
        }
    }

    [Fact]
    public void AMalformedGlyphOfAnInstanceIsEmptyInItsSubset()
    {
        var face = LoadFace("noto-sans-variable/NotoSans-Variable.subset.ttf");
        var a = face.MapCodePoint('A');
        var b = face.MapCodePoint('B');
        var tables = new SortedDictionary<uint, byte[]>();
        foreach (var tag in face.TableTags)
        {
            Assert.True(face.TryGetTable(tag, out var table));
            tables[tag] = table.ToArray();
        }

        // The last point of the first contour of A is beyond the end of its data
        var isLong = BinaryPrimitives.ReadInt16BigEndian(tables[FontTags.Head].AsSpan(50)) != 0;
        var offset = isLong ? (int)BinaryPrimitives.ReadUInt32BigEndian(tables[FontTags.Loca].AsSpan(a * 4)) : BinaryPrimitives.ReadUInt16BigEndian(tables[FontTags.Loca].AsSpan(a * 2)) * 2;
        BinaryPrimitives.WriteUInt16BigEndian(tables[FontTags.Glyf].AsSpan(offset + 10), 0xFFF0);
        var malformed = Assert.Single(FontLoader.Load(FontSubsetter.WriteSfnt(0x00010000, tables), face.Data.Environment));
        var axes = new int[face.Axes.Length];
        for (var i = 0; i < axes.Length; i++)
        {
            axes[i] = face.Axes[i].Maximum;
        }

        var font = PdfFont.FromFace(malformed.WithCoordinates(axes));
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().BeginText().SetFont(font, 12).ShowGlyphs([new PdfGlyph(a, 0, 0), new PdfGlyph(b, 10, 0)], "AB").EndText();

        Assert.Equal("AB", PdfDocument.Open(document.ToByteArray()).Pages[0].ExtractText());
    }

    [Fact]
    public void InstancesOfAVariableFontAreDistinctFonts()
    {
        var root = LoadFace("noto-sans-variable/NotoSans-Variable.subset.ttf");
        var light = PdfFont.FromFace(root.WithCoordinates([300 << 16]));
        var black = PdfFont.FromFace(root.WithCoordinates([900 << 16]));
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4).CreateContentBuilder()
            .DrawText("ABe", light, 12, 50, 800)
            .DrawText("ABe", black, 12, 50, 780);

        var page = PdfDocument.Open(document.ToByteArray()).Pages[0];

        Assert.NotEqual(light.PostScriptName, black.PostScriptName);
        Assert.Contains("_300wght", light.PostScriptName);
        Assert.Contains("_900wght", black.PostScriptName);
        Assert.True(black.GetTextWidth("ABe", 12) > light.GetTextWidth("ABe", 12));
        Assert.Equal("ABe\nABe", page.ExtractText());
        Assert.HasCount(2, page.Resources!.Get<PdfDictionary>(PdfNames.Font)!.Keys);
    }

    [Fact]
    public void CffTwoFontIsEmbeddedAsCff()
    {
        var font = PdfFont.Load(RepositoryPaths.Fonts / "noto-sans-cjk-variable/NotoSansCJKjp-Variable.subset.otf");
        var face = LoadFace("noto-sans-cjk-variable/NotoSansCJKjp-Variable.subset.otf");
        var text = string.Concat(Enumerable.Range(0x21, 0xFFFF - 0x21).Where(c => c is < 0xD800 or > 0xDFFF && face.MapCodePoint(c) != 0).Take(5).Select(char.ConvertFromUtf32));
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText(text, font, 12, 50, 800);

        var page = PdfDocument.Open(document.ToByteArray()).Pages[0];

        var fonts = page.Resources!.Get<PdfDictionary>(PdfNames.Font)!;
        var type0 = Assert.IsType<PdfDictionary>(fonts.GetResolved(Assert.Single(fonts.Keys)));
        var cidFont = Assert.IsType<PdfDictionary>(type0.Get<PdfArray>(PdfNames.DescendantFonts)!.GetResolved(0));
        Assert.Equal("CIDFontType0", cidFont.GetName(PdfNames.Subtype)!.Value);
        Assert.Equal(text, page.ExtractText());
    }

    [Theory]
    [InlineData(0x0002)]
    [InlineData(0x0200)]
    public void EmbeddingRestrictionsCanBeIgnored(int fsType)
    {
        var data = GetFontWithPermissions(fsType);

        Assert.Throws<UnsupportedPdfFeatureException>(() => PdfFont.Load(data));
        var font = PdfFont.Load(data, 0, new PdfFontOptions { IgnoreEmbeddingRestrictions = true });
        Assert.True(font.CanEncode("A"));
    }

    [Theory]
    [InlineData(0x0000, false, true)]
    [InlineData(0x0108, false, false)]
    [InlineData(0x0100, false, false)]
    [InlineData(0x0108, true, true)]
    public void AFontWhoseLicenseForbidsSubsettingIsEmbeddedWithAllItsGlyphs(int fsType, bool ignoreRestrictions, bool isSubset)
    {
        var data = GetFontWithPermissions(fsType);
        var document = new PdfDocument();
        var font = PdfFont.Load(data, 0, new PdfFontOptions { IgnoreEmbeddingRestrictions = ignoreRestrictions });
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("Hi", font, 12, 50, 800);

        var page = PdfDocument.Open(document.ToByteArray()).Pages[0];

        var fonts = page.Resources!.Get<PdfDictionary>(PdfNames.Font)!;
        var type0 = Assert.IsType<PdfDictionary>(fonts.GetResolved(Assert.Single(fonts.Keys)));
        var cidFont = Assert.IsType<PdfDictionary>(type0.Get<PdfArray>(PdfNames.DescendantFonts)!.GetResolved(0));
        var descriptor = cidFont.Get<PdfDictionary>(PdfNames.FontDescriptor)!;
        Assert.Equal("Hi", page.ExtractText());
        foreach (var name in new[] { type0.GetName(PdfNames.BaseFont)!.Value, cidFont.GetName(PdfNames.BaseFont)!.Value, descriptor.GetName(PdfNames.FontName)!.Value })
        {
            Assert.Equal(isSubset, name.Contains('+', StringComparison.Ordinal));
        }

        var face = FontLoader.Load(data, new PooledFontEnvironment(FontResourceLimits.Default, 64 * 1024 * 1024))[0];
        var wholeProgram = FontSubsetter.SubsetTrueType(face, new SortedSet<int>(Enumerable.Range(0, face.GlyphCount)));
        Assert.Equal(!isSubset, descriptor.Get<PdfStream>(PdfNames.FontFile2)!.GetDecodedData().AsSpan().SequenceEqual(wholeProgram));
    }

    private static byte[] GetFontWithPermissions(int fsType)
    {
        var data = File.ReadAllBytes(RepositoryPaths.Fonts / "noto-sans/NotoSans-Regular.subset.ttf");
        var record = 12;
        while (BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(record)) != FontTags.Os2)
        {
            record += 16;
        }

        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(record + 8)) + 8), (ushort)fsType);
        return data;
    }

    [Fact]
    public void SymbolHasTheGreekLetters()
    {
        var font = PdfFont.GetStandardFont(PdfStandardFont.Symbol);
        foreach (var letter in "ΑΒΓΔΕΖΗΘΙΚΛΜΝΞΟΠΡΣΤΥΦΧΨΩαβγδεζηθικλμνξοπρστυφχψως")
        {
            Assert.True(font.CanEncode(letter.ToString()), $"U+{(int)letter:X4}");
        }

        // The codes of the signs that have the glyphs of these letters (ISO 32000-2, D.5)
        var page = new PdfDocument().Pages.Add(PdfSize.A4);
        page.CreateContentBuilder().BeginText().SetFont(font, 10).ShowText("\u0394\u2206\u03A9\u2126\u03BC\u00B5").EndText();
        Assert.Equal("BT\n/F1 10 Tf\n(DDWWmm) Tj\nET\n", System.Text.Encoding.ASCII.GetString(page.GetContentData()));
    }

    [Fact]
    public void InvisibleText()
    {
        const string Family = "\U0001F468\u200D\U0001F469\u200D\U0001F467";
        const string Flag = "\U0001F1EB\U0001F1F7";
        const string SkinTone = "\U0001F44D\U0001F3FD";
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A4);

        #region Pdf_DrawInvisibleText
        // An emoji drawn as an image, over the text it stands for
        page.CreateContentBuilder()
            .DrawInvisibleText([new PdfTextCluster(Family, X: 0, Y: 0, Width: 20), new PdfTextCluster("ok", X: 20, Y: 0, Width: 15)], fontSize: 16, PdfMatrix.CreateTranslation(50, 700));
        #endregion

        page.CreateContentBuilder().DrawInvisibleText([new(Flag, 0, 0, 16), new(SkinTone, 16, 0, 0)], 16, PdfMatrix.CreateTranslation(50, 600));

        var reopened = PdfDocument.Open(document.ToByteArray());
        Assert.Equal(Family + "ok\n" + Flag + SkinTone, reopened.Pages[0].ExtractText());

        // Nothing is painted
        using var image = PdfRenderer.RenderPage(reopened.Pages[0], new PdfRenderOptions { Dpi = 36, UseSystemFonts = false });
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                Assert.Equal(new Meziantou.Framework.Imaging.Rgba32(255, 255, 255, 255), image.Frames[0][x, y]);
            }
        }
    }

    [Fact]
    public void InvisibleTextKeepsTheGraphicsStateAndLeavesOutWhatCannotBeText()
    {
        var font = PdfFont.Load(RepositoryPaths.Fonts / "noto-sans/NotoSans-Regular.subset.ttf");
        var document = new PdfDocument();
        var builder = document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("A", font, 12, 50, 800);
        builder.DrawInvisibleText([new("\uFEFF\uD800\u0001b\uE000", 0, 0, 10)], 12, PdfMatrix.CreateTranslation(50, 780));
        builder.DrawInvisibleText([new("\u0001", 0, 0, 10)], 12, PdfMatrix.Identity);
        builder.BeginText().MoveTextPosition(50, 760).ShowText("B").EndText();

        Assert.Equal("A\nb\uE000\nB", PdfDocument.Open(document.ToByteArray()).Pages[0].ExtractText());
        Assert.Throws<ArgumentOutOfRangeException>(() => builder.DrawInvisibleText([], 0, PdfMatrix.Identity));
        Assert.Throws<ArgumentException>(() => builder.DrawInvisibleText([new("a", 0, 0, -1)], 12, PdfMatrix.Identity));
        Assert.Throws<ArgumentException>(() => builder.DrawInvisibleText([new("a", double.NaN, 0, 1)], 12, PdfMatrix.Identity));
    }

    [Fact]
    public void InvisibleTextKeepsTheBracketsOfRightToLeftText()
    {
        // The clusters of "(א) ⧑" in logical order, at their place in the line displayed from right to left
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4).CreateContentBuilder()
            .DrawInvisibleText([new("(", 40, 0, 10), new("א", 30, 0, 10), new(")", 20, 0, 10), new("⧑", 0, 0, 10)], 10, PdfMatrix.CreateTranslation(50, 700));

        Assert.Equal("(א) ⧑", PdfDocument.Open(document.ToByteArray()).Pages[0].ExtractText());
    }

    [Theory]
    [InlineData("a(b)", false)]
    [InlineData("(1)", true)]
    [InlineData("a(א)", true)]
    public void InvisibleTextHasAReplacementTextForTheBracketsThatCanBeMirrored(string text, bool expected)
    {
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4).CreateContentBuilder()
            .DrawInvisibleText([.. text.Select((c, index) => new PdfTextCluster(c.ToString(), index * 10, 0, 10))], 10, PdfMatrix.CreateTranslation(50, 700));

        var page = PdfDocument.Open(document.ToByteArray()).Pages[0];
        Assert.Equal(expected, System.Text.Encoding.Latin1.GetString(page.GetContentData()).Contains("ActualText", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("The scanned page", 1)]
    [InlineData("\u05E9\u05DC\u05D5\u05DD \u05E2\u05D5\u05DC\u05DD", -1)]
    public void InvisibleTextHasAGlyphForEachCharacterOfAWord(string text, int direction)
    {
        var words = text.Split(' ');
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4).CreateContentBuilder()
            .DrawInvisibleText([.. words.Select((word, index) => new PdfTextCluster(word, direction * index * 80, 0, 10 * word.Length))], 10, PdfMatrix.CreateTranslation(200, 700));

        var page = PdfDocument.Open(document.ToByteArray()).Pages[0];

        Assert.Equal(text, page.ExtractText());

        // One string for each word: a CID of 4 digits for each character
        var content = System.Text.Encoding.Latin1.GetString(page.GetContentData());
        Assert.Equal(words.Select(word => word.Length * 4), System.Text.RegularExpressions.Regex.Matches(content, "<(?<cids>[0-9A-F]+)> Tj", System.Text.RegularExpressions.RegexOptions.ExplicitCapture, TimeSpan.FromSeconds(10)).Select(match => match.Groups["cids"].Length));
    }

    [Fact]
    public void InvisibleTextOfBothDirectionsKeepsItsOrder()
    {
        const string Text = "ab\u05D0\u05D112";
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawInvisibleText([new(Text, 0, 0, 60)], 10, PdfMatrix.CreateTranslation(50, 700));

        Assert.Equal(Text, PdfDocument.Open(document.ToByteArray()).Pages[0].ExtractText());
    }

    private sealed class OutlineRecorder : OutlineSink
    {
        public System.Text.StringBuilder Operators { get; } = new();

        public List<double> Coordinates { get; } = [];

        public override void MoveTo(double x, double y) => Add('M', x, y);

        public override void LineTo(double x, double y) => Add('L', x, y);

        public override void QuadraticTo(double controlX, double controlY, double x, double y) => Add('Q', controlX, controlY, x, y);

        public override void CubicTo(double control1X, double control1Y, double control2X, double control2Y, double x, double y) => Add('C', control1X, control1Y, control2X, control2Y, x, y);

        public override void Close() => Operators.Append('Z');

        private void Add(char value, params ReadOnlySpan<double> coordinates)
        {
            Operators.Append(value);
            Coordinates.AddRange(coordinates);
        }
    }

    [Fact]
    public void SubsetOfGlyphsThatOverlapIsBounded()
    {
        // The offsets go back and forth: every other glyph is the whole glyf table, and a subset of all of them would be
        // the table times the glyphs
        var face = LoadFace("noto-sans/NotoSans-Regular.subset.ttf");
        var tables = new SortedDictionary<uint, byte[]>();
        foreach (var tag in face.TableTags)
        {
            Assert.True(face.TryGetTable(tag, out var table));
            tables[tag] = table.ToArray();
        }

        var loca = new byte[(face.GlyphCount + 1) * 4];
        for (var glyph = 1; glyph <= face.GlyphCount; glyph += 2)
        {
            BinaryPrimitives.WriteUInt32BigEndian(loca.AsSpan(glyph * 4), (uint)tables[FontTags.Glyf].Length);
        }

        tables[FontTags.Loca] = loca;
        BinaryPrimitives.WriteInt16BigEndian(tables[FontTags.Head].AsSpan(50), 1);
        var overlapping = Assert.Single(FontLoader.Load(FontSubsetter.WriteSfnt(0x00010000, tables), face.Data.Environment));

        Assert.Throws<InvalidFontException>(() => FontSubsetter.SubsetTrueType(overlapping, Enumerable.Range(0, face.GlyphCount)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFontThatCannotBeWrittenFailsEachSave(bool extractFirst)
    {
        // The font of the previous test: the subset of glyphs that overlap is refused
        var face = LoadFace("noto-sans/NotoSans-Regular.subset.ttf");
        var tables = new SortedDictionary<uint, byte[]>();
        foreach (var tag in face.TableTags)
        {
            Assert.True(face.TryGetTable(tag, out var table));
            tables[tag] = table.ToArray();
        }

        var loca = new byte[(face.GlyphCount + 1) * 4];
        for (var glyph = 1; glyph <= face.GlyphCount; glyph += 2)
        {
            BinaryPrimitives.WriteUInt32BigEndian(loca.AsSpan(glyph * 4), (uint)tables[FontTags.Glyf].Length);
        }

        tables[FontTags.Loca] = loca;
        BinaryPrimitives.WriteInt16BigEndian(tables[FontTags.Head].AsSpan(50), 1);
        var font = PdfFont.Load(FontSubsetter.WriteSfnt(0x00010000, tables));
        var text = string.Concat(Enumerable.Range('a', 26).Where(letter => face.MapCodePoint(letter) is > 0 and var glyph && glyph % 2 == 0).Select(letter => (char)letter));
        Assert.HasCountGreaterThan(2, text);
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A4);
        page.CreateContentBuilder().DrawText(text, font, 12, 50, 500);

        if (extractFirst)
        {
            Assert.Throws<InvalidFontException>(() => page.ExtractText());
        }

        Assert.Throws<InvalidFontException>(() => document.ToByteArray());
        Assert.Throws<InvalidFontException>(() => document.ToByteArray());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(9)]
    public void AGlyphShorterThanItsHeaderIsEmptyInTheSubset(int length)
    {
        var face = LoadFace("noto-sans/NotoSans-Regular.subset.ttf");
        var tables = new SortedDictionary<uint, byte[]>();
        foreach (var tag in face.TableTags)
        {
            Assert.True(face.TryGetTable(tag, out var table));
            tables[tag] = table.ToArray();
        }

        // Every glyph is empty but the glyph 1, whose data is too short
        var loca = new byte[(face.GlyphCount + 1) * 4];
        for (var glyph = 2; glyph <= face.GlyphCount; glyph++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(loca.AsSpan(glyph * 4), (uint)length);
        }

        tables[FontTags.Loca] = loca;
        BinaryPrimitives.WriteInt16BigEndian(tables[FontTags.Head].AsSpan(50), 1);
        var truncated = Assert.Single(FontLoader.Load(FontSubsetter.WriteSfnt(0x00010000, tables), face.Data.Environment));

        var program = FontSubsetter.SubsetTrueType(truncated, [1]);

        for (var i = 0; i < BinaryPrimitives.ReadUInt16BigEndian(program.AsSpan(4)); i++)
        {
            var record = program.AsSpan(12 + (i * 16));
            tables[BinaryPrimitives.ReadUInt32BigEndian(record)] = program.AsSpan((int)BinaryPrimitives.ReadUInt32BigEndian(record[8..]), (int)BinaryPrimitives.ReadUInt32BigEndian(record[12..])).ToArray();
        }

        var subset = Assert.Single(FontLoader.Load(FontSubsetter.WriteSfnt(0x00010000, tables), face.Data.Environment));
        using var scratch = new GlyphScratch(face.Data.Environment.CreateAllocator("test"));
        Assert.False(truncated.TryGetGlyphBounds(1, scratch, out _));
        Assert.False(subset.TryGetGlyphBounds(1, scratch, out _));
        Assert.Empty(tables[FontTags.Glyf]);
    }

    [Fact]
    public void ClosureHasTheComponentsOfCompositeGlyphs()
    {
        var face = LoadFace("noto-sans/NotoSans-Regular.subset.ttf");
        var eacute = face.MapCodePoint(0xE9);

        var closure = FontSubsetter.GetClosure(face, [eacute, -1, face.GlyphCount]);

        Assert.Contains(0, closure);
        Assert.Contains(eacute, closure);
        Assert.DoesNotContain(-1, closure);
        Assert.DoesNotContain(face.GlyphCount, closure);
    }

    [Fact]
    public void ShowGlyphsAtTheirPositions()
    {
        var font = (EmbeddedPdfFont)PdfFont.Load(RepositoryPaths.Fonts / "noto-sans/NotoSans-Regular.subset.ttf");
        var a = font.Face.MapCodePoint('A');
        var b = font.Face.MapCodePoint('B');
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4).CreateContentBuilder()
            .BeginText()
            .SetFont(font, 10)
            .ShowGlyphs([new PdfGlyph(a, 0, 0), new PdfGlyph(b, 20, 0), new PdfGlyph(a, 30, 5)], "ABA")
            .EndText();

        var page = PdfDocument.Open(document.ToByteArray()).Pages[0];
        var content = System.Text.Encoding.Latin1.GetString(page.GetContentData());
        var widthA = font.GetWidth(a);
        var widthB = font.GetWidth(b);

        // The second glyph is 20 units from the origin, 2000 thousandths of the font size; the third one is raised by 5
        var expected = FormattableString.Invariant($"BT\n/F1 10 Tf\n[<{a:X4}>{widthA - 2000}<{b:X4}>] TJ\n5 Ts\n[{widthB + 2000 - 3000}<{a:X4}>] TJ\n0 Ts\nET\n");
        Assert.Equal(expected, content);

        // The gaps between the glyphs are wider than a space
        Assert.Equal("A B A", page.ExtractText());
    }

    [Fact]
    public void ShowGlyphsOfALigature()
    {
        var font = (EmbeddedPdfFont)PdfFont.Load(RepositoryPaths.Fonts / "noto-sans/NotoSans-Regular.subset.ttf");
        var shaped = font.Shape("office");
        var glyphs = new List<PdfGlyph>();
        var x = 0d;
        foreach (var glyph in shaped.Glyphs)
        {
            x -= glyph.Adjustment / 100;
            glyphs.Add(new PdfGlyph(glyph.Glyph, x, 0));
            x += font.GetWidth(glyph.Glyph) / 100;
        }

        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().BeginText().SetFont(font, 10).ShowGlyphs([.. glyphs], "office").EndText();

        var page = PdfDocument.Open(document.ToByteArray()).Pages[0];

        // The ffi ligature maps to its three characters in the ToUnicode CMap: no replacement text
        Assert.HasCountLessThan(6, glyphs);
        Assert.DoesNotContain("ActualText", System.Text.Encoding.Latin1.GetString(page.GetContentData()), StringComparison.Ordinal);
        Assert.Equal("office", page.ExtractText());
    }

    [Fact]
    public void ShowGlyphsOfARightToLeftRun()
    {
        const string Text = "مرحبا";
        var font = (EmbeddedPdfFont)PdfFont.Load(RepositoryPaths.Fonts / "noto-naskh-arabic/NotoNaskhArabic-Regular.subset.ttf");
        var shaped = font.Shape(Text);
        var glyphs = new List<PdfGlyph>();
        var x = 0d;
        foreach (var glyph in shaped.Glyphs)
        {
            x -= glyph.Adjustment / 100;
            glyphs.Add(new PdfGlyph(glyph.Glyph, x, glyph.Rise / 100));
            x += font.GetWidth(glyph.Glyph) / 100;
        }

        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().BeginText().SetFont(font, 10).ShowGlyphs([.. glyphs], Text).EndText();

        var page = PdfDocument.Open(document.ToByteArray()).Pages[0];

        Assert.Contains("ActualText", System.Text.Encoding.Latin1.GetString(page.GetContentData()), StringComparison.Ordinal);
        Assert.Equal(Text, page.ExtractText());
    }

    [Theory]
    [InlineData("small", "SMALL")]
    [InlineData("Straße", "STRASSE")]
    public void ShowGlyphsOfOtherCharacters(string text, string shown)
    {
        var font = (EmbeddedPdfFont)PdfFont.Load(RepositoryPaths.Fonts / "noto-sans/NotoSans-Regular.subset.ttf");
        var glyphs = shown.Select((c, index) => new PdfGlyph(font.Face.MapCodePoint(c), index * 10, 0)).ToArray();

        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().BeginText().SetFont(font, 10).ShowGlyphs(glyphs, text).EndText();

        var page = PdfDocument.Open(document.ToByteArray()).Pages[0];

        // The text is the replacement text, but each glyph has its own character in the ToUnicode CMap (PDF/UA-1, 7.21.7)
        Assert.Equal(text, page.ExtractText());
        var fonts = page.Resources!.Get<PdfDictionary>(PdfNames.Font)!;
        var fontDictionary = fonts.Get<PdfDictionary>(Assert.Single(fonts).Key)!;
        var toUnicode = System.Text.Encoding.Latin1.GetString(fontDictionary.Get<PdfStream>(PdfNames.ToUnicode)!.GetDecodedData());
        Assert.All(shown.Distinct(), c => Assert.Contains($"<{font.Face.MapCodePoint(c):X4}> <{(int)c:X4}>", toUnicode, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Hello World", "Hello World")]
    [InlineData("Straße é", "Straße é")]
    [InlineData("", "")]

    // The characters that are not shown have no glyph
    [InlineData("a\u00ADb", "ab")]
    [InlineData("a\tb", "ab")]
    public void MapGlyphs_OneGlyphForEachCharacter(string text, string shown)
    {
        var font = (EmbeddedPdfFont)PdfFont.Load(RepositoryPaths.Fonts / "noto-sans/NotoSans-Regular.subset.ttf");
        var glyphs = shown.Select(c => new ShapedGlyph(font.Face.MapCodePoint(c), 0, 0)).ToArray();

        var mappings = font.MapGlyphs(glyphs, text, out var inOrder);

        Assert.True(inOrder);
        Assert.Equal(shown.Select(c => (font.Face.MapCodePoint(c), c.ToString())), mappings);

        // The general case, for the runs whose glyphs show several characters, gives the same text
        Assert.Equal(mappings, font.MapGlyphs(glyphs.Select(glyph => glyph.Glyph).ToArray(), text, out inOrder));
        Assert.True(inOrder);
    }

    [Fact]
    public void ShowGlyphsOfASoftHyphen()
    {
        var font = (EmbeddedPdfFont)PdfFont.Load(RepositoryPaths.Fonts / "noto-sans/NotoSans-Regular.subset.ttf");
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().BeginText().SetFont(font, 10).ShowGlyphs([new PdfGlyph(font.Face.MapCodePoint('-'), 0, 0)], "\u00AD").EndText();

        var page = PdfDocument.Open(document.ToByteArray()).Pages[0];

        Assert.DoesNotContain("ActualText", System.Text.Encoding.Latin1.GetString(page.GetContentData()), StringComparison.Ordinal);
        Assert.Equal("\u00AD", page.ExtractText());
    }

    [Fact]
    public void ShowGlyphsWithoutText()
    {
        var font = (EmbeddedPdfFont)PdfFont.Load(RepositoryPaths.Fonts / "noto-sans/NotoSans-Regular.subset.ttf");
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().BeginText().SetFont(font, 10).ShowGlyphs([new PdfGlyph(font.Face.MapCodePoint('A'), 0, 0)]).EndText();

        var page = PdfDocument.Open(document.ToByteArray()).Pages[0];

        Assert.Single(page.Resources!.Get<PdfDictionary>(PdfNames.Font)!);
        Assert.Equal("", page.ExtractText().Trim('\uFFFD'));
    }

    [Fact]
    public void ShowGlyphsChecksTheGlyphsAndTheFont()
    {
        var font = (EmbeddedPdfFont)PdfFont.Load(RepositoryPaths.Fonts / "noto-sans/NotoSans-Regular.subset.ttf");
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A4);
        var builder = page.CreateContentBuilder();

        Assert.Throws<InvalidOperationException>(() => builder.ShowGlyphs([new PdfGlyph(1, 0, 0)]));
        builder.BeginText().SetFont(PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 10);
        Assert.Throws<InvalidOperationException>(() => builder.ShowGlyphs([new PdfGlyph(1, 0, 0)]));
        builder.SetFont(font, 0);
        Assert.Throws<InvalidOperationException>(() => builder.ShowGlyphs([new PdfGlyph(1, 0, 0)]));
        builder.SetFont(font, 10);
        var length = page.GetContentData().Length;
        Assert.Throws<ArgumentOutOfRangeException>(() => builder.ShowGlyphs([new PdfGlyph(1, 0, 0), new PdfGlyph(font.Face.GlyphCount, 0, 0)]));
        Assert.Throws<ArgumentException>(() => builder.ShowGlyphs([new PdfGlyph(1, double.NaN, 0)]));
        Assert.HasCount(length, page.GetContentData());
    }


    [Theory]
    [InlineData("color-fonts/twemoji_smiley-glyf_colr_1.ttf")]
    [InlineData("color-fonts/twemoji_smiley-cff2_colr_1.otf")]
    [InlineData("color-fonts/twemoji_smiley-sbix.ttf")]
    [InlineData("noto-color-emoji/Noto-COLRv1.subset.ttf")]
    public void ColorGlyphsAreDrawnWithTheirColors(string path)
    {
        const string Smiley = "\U0001F601";
        var font = PdfFont.Load(RepositoryPaths.Fonts / path);
        Assert.True(font.HasColorGlyphs);
        var document = new PdfDocument();
        var page = document.Pages.Add(new PdfSize(100, 100));
        page.CreateContentBuilder().DrawText(path.Contains("Noto", StringComparison.Ordinal) ? "\U0001F600" : Smiley, font, 64, 18, 30);

        var reopened = PdfDocument.Open(document.ToByteArray()).Pages[0];
        Assert.Equal(path.Contains("Noto", StringComparison.Ordinal) ? "\U0001F600" : Smiley, reopened.ExtractText());
        var fonts = reopened.Resources!.Get<PdfDictionary>(PdfNames.Font)!;
        Assert.Contains(fonts.Keys, key => fonts.Get<PdfDictionary>(key)!.GetName(PdfNames.Subtype)!.Value == "Type3");
        Assert.True(CountColoredPixels(reopened) > 500);
    }

    [Fact]
    public void AGlyphThatIsTheMirrorImageOfAnotherIsDrawnMirrored()
    {
        // B has one transparent pixel, in the top left corner of its 6 by 8 pixels; D is B mirrored
        var builder = FontSamples.BitmapBoxes();
        builder.BitmapStrikes.RemoveAt(1);
        builder.BitmapStrikes[0].Glyphs.RemoveAll(glyph => glyph.GlyphId == FontSamples.BitmapD);
        builder.BitmapStrikes[0].Glyphs.Add(new FontBitmapGlyph(FontSamples.BitmapD, 0, 0, 0, 0, []) { MirrorOf = FontSamples.BitmapB });
        var font = PdfFont.Load(builder.Build());

        Assert.Equal((false, true), DrawCorners("B"));
        Assert.Equal((true, false), DrawCorners("D"));

        (bool Left, bool Right) DrawCorners(string text)
        {
            var document = new PdfDocument();
            document.Pages.Add(new PdfSize(160, 160)).CreateContentBuilder().DrawText(text, font, 160, 0, 0);
            using var image = PdfDocument.Open(document.ToByteArray()).Pages[0].Render(new PdfRenderOptions { Dpi = 72 });

            // A pixel of the strike is 10 points: the box goes from 10 to 70, and its top is 80 above the baseline
            return (image.Frames[0][15, 85].R < 128, image.Frames[0][65, 85].R < 128);
        }
    }

    [Fact]
    public void ColorGlyphsCanBeDrawnAsOutlines()
    {
        var font = PdfFont.Load(RepositoryPaths.Fonts / "color-fonts/twemoji_smiley-glyf_colr_1.ttf", 0, new PdfFontOptions { ColorGlyphs = PdfColorGlyphs.Monochrome });
        Assert.False(font.HasColorGlyphs);
        var document = new PdfDocument();
        var page = document.Pages.Add(new PdfSize(100, 100));
        page.CreateContentBuilder().DrawText("\U0001F601", font, 64, 18, 30);

        var reopened = PdfDocument.Open(document.ToByteArray()).Pages[0];
        var fonts = reopened.Resources!.Get<PdfDictionary>(PdfNames.Font)!;
        Assert.Equal("Type0", fonts.Get<PdfDictionary>(Assert.Single(fonts.Keys))!.GetName(PdfNames.Subtype)!.Value);
        Assert.Equal(0, CountColoredPixels(reopened));
    }

    [Fact]
    public void ColorGlyphsAndOutlinesAreMixedInARun()
    {
        // A and B are PNG images of the CBDT table, C is an outline
        var font = PdfFont.Load(RepositoryPaths.Fonts / "synthetic/color-bitmaps.ttf");
        var document = new PdfDocument();
        var page = document.Pages.Add(new PdfSize(200, 60));
        page.CreateContentBuilder().DrawText("CABC", font, 40, 10, 15);

        var bytes = document.ToByteArray();
        var reopened = PdfDocument.Open(bytes).Pages[0];
        Assert.Equal("CABC", reopened.ExtractText());
        var fonts = reopened.Resources!.Get<PdfDictionary>(PdfNames.Font)!;
        Assert.Equal(["Type0", "Type3"], fonts.Keys.Select(key => fonts.Get<PdfDictionary>(key)!.GetName(PdfNames.Subtype)!.Value).Order(StringComparer.Ordinal));
        Assert.Equal(font.GetTextWidth("CABC", 40), reopened.ExtractTextLayout().Lines.Single().Bounds.Width, 0.5);
        Assert.True(CountColoredPixels(reopened) > 100);
    }

    [Theory]
    [InlineData("\U0001F600 \U0001F308")]
    [InlineData(" \U0001F600  \U0001F308 ")]
    [InlineData("\U0001F44D\U0001F3FD \U0001F468\u200D\U0001F469\u200D\U0001F467\U0001F469\u200D\U0001F680")]
    public void EmojiAndTheirSpacesAreShownWithOneFont(string text)
    {
        var font = PdfFont.Load(RepositoryPaths.Fonts / "noto-color-emoji/Noto-COLRv1.subset.ttf");
        var document = new PdfDocument();
        document.Pages.Add(new PdfSize(300, 60)).CreateContentBuilder().DrawText(text, font, 40, 10, 15);

        var reopened = PdfDocument.Open(document.ToByteArray()).Pages[0];

        Assert.Equal(string.Join(' ', text.Split(' ', StringSplitOptions.RemoveEmptyEntries)), string.Join(' ', reopened.ExtractText().Split(' ', StringSplitOptions.RemoveEmptyEntries)));

        // The outlines of the font show nothing: no glyph has a text in their font
        var fonts = reopened.Resources!.Get<PdfDictionary>(PdfNames.Font)!;
        var outlines = fonts.Keys.Select(key => fonts.Get<PdfDictionary>(key)!).Single(value => value.GetName(PdfNames.Subtype)!.Value == "Type0");
        Assert.DoesNotContain("beginbfchar", System.Text.Encoding.ASCII.GetString(outlines.Get<PdfStream>(PdfName.Create("ToUnicode"))?.GetDecodedData() ?? []), StringComparison.Ordinal);
    }

    [Fact]
    public void ColorFontsHaveTheMetricsTheReadersNeed()
    {
        var font = PdfFont.Load(RepositoryPaths.Fonts / "noto-color-emoji/Noto-COLRv1.subset.ttf");
        var document = new PdfDocument();
        document.Pages.Add(new PdfSize(300, 60)).CreateContentBuilder().DrawText("\U0001F600", font, 40, 10, 15);

        var fonts = PdfDocument.Open(document.ToByteArray()).Pages[0].Resources!.Get<PdfDictionary>(PdfNames.Font)!;
        var type3 = fonts.Keys.Select(key => fonts.Get<PdfDictionary>(key)!).Single(value => value.GetName(PdfNames.Subtype)!.Value == "Type3");

        // The box contains the ascent and the descent of the font, and the glyph; the glyph named "m" is 0.6 em wide
        var box = type3.Get<PdfArray>(PdfNames.FontBBox)!;
        Assert.True(box.GetNumber(1) < 0 && box.GetNumber(2) > 500 && box.GetNumber(3) > 500);
        Assert.Equal("m", type3.Get<PdfDictionary>(PdfNames.Encoding)!.Get<PdfArray>(PdfName.Create("Differences"))!.GetResolved(1)!.ToString()!.TrimStart('/'));
        Assert.Equal(600, type3.Get<PdfArray>(PdfName.Create("Widths"))!.GetNumber(0));
    }

    [Fact]
    public void BitmapOnlyFontsAreDrawnWithTheirImages()
    {
        // The font without its outlines: every glyph is a Type 3 glyph
        var data = File.ReadAllBytes(RepositoryPaths.Fonts / "synthetic/color-bitmaps.ttf");
        var tableCount = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(4));
        for (var record = 12; record < 12 + (tableCount * 16); record += 16)
        {
            if (data.AsSpan(record, 4).SequenceEqual("glyf"u8) || data.AsSpan(record, 4).SequenceEqual("loca"u8))
            {
                data[record + 3] = (byte)'X';
            }
        }

        var font = PdfFont.Load(data);
        Assert.True(font.HasColorGlyphs);
        var document = new PdfDocument();
        var page = document.Pages.Add(new PdfSize(200, 60));
        page.CreateContentBuilder().DrawText("AB A", font, 40, 10, 15);

        var reopened = PdfDocument.Open(document.ToByteArray()).Pages[0];
        Assert.Equal("AB A", reopened.ExtractText());
        var fonts = reopened.Resources!.Get<PdfDictionary>(PdfNames.Font)!;
        Assert.Equal("Type3", fonts.Get<PdfDictionary>(Assert.Single(fonts.Keys))!.GetName(PdfNames.Subtype)!.Value);
        Assert.True(CountColoredPixels(reopened) > 100);
    }

    [Fact]
    public void ColorGlyphsOfManyPaintsAreDrawn()
    {
        // The glyphs of the test font of the COLR table: gradients, transformations, clips and compositions
        var face = LoadFace("color-fonts/test_glyphs-glyf_colr_1.ttf");
        var text = string.Concat(Enumerable.Range(0xF0000, 0x1000).Where(c => face.MapCodePoint(c) != 0).Select(char.ConvertFromUtf32));
        var font = PdfFont.FromFace(face);
        var document = new PdfDocument();
        var page = document.Pages.Add(new PdfSize(2000, 200));
        var builder = page.CreateContentBuilder().BeginText().SetFont(font, 8).MoveTextPosition(5, 100);
        foreach (var chunk in text.Chunk(100))
        {
            builder.ShowText(new string(chunk)).MoveTextPosition(0, -10);
        }

        builder.EndText();

        var reopened = PdfDocument.Open(document.ToByteArray()).Pages[0];
        Assert.Equal(text.EnumerateRunes().Count(), reopened.ExtractText().EnumerateRunes().Count(rune => rune.Value >= 0xF0000));
        var fonts = reopened.Resources!.Get<PdfDictionary>(PdfNames.Font)!;
        Assert.NotEmpty(fonts.Keys);
        Assert.True(CountColoredPixels(reopened) > 1000);
    }

    [Fact]
    public void FallbackFonts()
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(new PdfSize(300, 100));

        #region PdfFont_FallbackFonts
        var text = PdfFont.Load(RepositoryPaths.Fonts / "noto-sans/NotoSans-Regular.subset.ttf");
        var emoji = PdfFont.Load(RepositoryPaths.Fonts / "noto-color-emoji/Noto-COLRv1.subset.ttf");

        // The emoji is shown with the color font, the rest of the text with Noto Sans
        page.CreateContentBuilder()
            .BeginText()
            .MoveTextPosition(10, 40)
            .ShowText("Office \U0001F600 AVATAR", text, 20, [emoji])
            .EndText();
        #endregion

        var reopened = PdfDocument.Open(document.ToByteArray()).Pages[0];
        Assert.Equal("Office \U0001F600 AVATAR", reopened.ExtractText());
        Assert.Equal(text.GetTextWidth("Office ", 20) + emoji.GetTextWidth("\U0001F600", 20) + text.GetTextWidth(" AVATAR", 20), text.GetTextWidth("Office \U0001F600 AVATAR", 20, [emoji]), 6);
        Assert.Throws<ArgumentException>(() => page.CreateContentBuilder().BeginText().ShowText("\u0E01", text, 20, [emoji]));
        Assert.True(CountColoredPixels(reopened) > 100);
    }

    [Fact]
    public void FallbackFontsHandleVariationSequencesOfTheCmapTable()
    {
        var text = PdfFont.Load(RepositoryPaths.Fonts / "noto-sans/NotoSans-Regular.subset.ttf");
        var emoji = PdfFont.Load(RepositoryPaths.Fonts / "noto-color-emoji/Noto-COLRv1.subset.ttf");
        var document = new PdfDocument();
        var page = document.Pages.Add(new PdfSize(300, 100));

        // The emoji font has no glyph for U+FE0F: it maps the sequences in the format 14 of its cmap table
        page.CreateContentBuilder()
            .BeginText()
            .MoveTextPosition(10, 40)
            .ShowText("I \u2764\uFE0F #\uFE0F 1", text, 20, [emoji])
            .EndText();

        // "#" followed by U+FE0F is the emoji of the color font, although the text font has "#"
        Assert.Equal(text.GetTextWidth("a", 20) + emoji.GetTextWidth("#\uFE0F", 20), text.GetTextWidth("a#\uFE0F", 20, [emoji]), 6);
        Assert.Equal(text.GetTextWidth("a#", 20), text.GetTextWidth("a#", 20, [emoji]), 6);
        Assert.Equal(text.GetTextWidth("I \u2764", 20, [emoji]), text.GetTextWidth("I \u2764\uFE0F", 20, [emoji]), 6);
        Assert.True(CountColoredPixels(PdfDocument.Open(document.ToByteArray()).Pages[0]) > 50);
    }

    [Fact]
    public void GradientsBetweenStopsOfDifferentOpacitiesInterpolateTheColorsMultipliedByTheirOpacity()
    {
        // From a transparent red to an opaque green: midway, the color is green at half opacity, not a mix of red and green
        var builder = FontSamples.ColorPaints(('D', new FontColorPaint.Glyph(3, new FontColorPaint.Linear(new FontColorLine(0, (0, 0, 0), (1, 1, 1)), 128, 0, 896, 0, 128, 768))));
        var font = PdfFont.Load(builder.Build());
        var document = new PdfDocument();
        var page = document.Pages.Add(new PdfSize(120, 100));

        // 1024 units per em at 102.4 points: a unit is a tenth of a point, the glyph covers (22.8, 10)-(99.6, 86.8)
        page.CreateContentBuilder().DrawText("D", font, 102.4, 10, 10);

        using var image = PdfDocument.Open(document.ToByteArray()).Pages[0].Render(new PdfRenderOptions { Dpi = 72 });
        var middle = image.Frames[0][61, 52];
        Assert.InRange(middle.R, 100, 160);
        Assert.InRange(middle.G, 230, 255);
        Assert.InRange(middle.B, 100, 160);
    }

    [Theory]
    [InlineData(9, 0xFFFFFF, 0xFF0000)] // Source atop: the source inside the backdrop
    [InlineData(10, 0xFF0000, 0x00FF00)] // Destination atop: the backdrop inside the source, and the rest of the source
    [InlineData(11, 0xFF0000, 0xFFFFFF)] // Xor: the parts where only one of them is
    public void OpaqueLayersAreComposed(int mode, int ring, int center)
    {
        // The source is the red outer rectangle (128, 0)-(896, 768), the backdrop the green inner one (384, 256)-(640, 512)
        var paint = new FontColorPaint.Composite(new FontColorPaint.Glyph(3, new FontColorPaint.Solid(0)), mode, new FontColorPaint.Glyph(5, new FontColorPaint.Solid(1)));
        var font = PdfFont.Load(FontSamples.ColorPaints(('D', paint)).Build());
        var document = new PdfDocument();
        document.Pages.Add(new PdfSize(120, 100)).CreateContentBuilder().DrawText("D", font, 102.4, 10, 10);

        using var image = PdfDocument.Open(document.ToByteArray()).Pages[0].Render(new PdfRenderOptions { Dpi = 72 });
        foreach (var (x, y, color) in new[] { (30, 20, ring), (61, 52, center) })
        {
            var pixel = image.Frames[0][x, y];
            Assert.InRange(pixel.R, Math.Max(0, (color >> 16) - 10), Math.Min(255, (color >> 16) + 10));
            Assert.InRange(pixel.G, Math.Max(0, ((color >> 8) & 0xFF) - 10), Math.Min(255, ((color >> 8) & 0xFF) + 10));
            Assert.InRange(pixel.B, Math.Max(0, (color & 0xFF) - 10), Math.Min(255, (color & 0xFF) + 10));
        }
    }

    private static int CountColoredPixels(PdfPage page)
    {
        using var image = page.Render(new PdfRenderOptions { Dpi = 72 });
        var frame = image.Frames[0];
        var count = 0;
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                var pixel = frame[x, y];
                if (Math.Abs(pixel.R - pixel.G) > 40 || Math.Abs(pixel.G - pixel.B) > 40 || Math.Abs(pixel.R - pixel.B) > 40)
                {
                    count++;
                }
            }
        }

        return count;
    }
    [Fact]
    public void SubsetOfACff2FontWithAnAdvanceThatACharstringCannotWrite()
    {
        var root = LoadFace("synthetic/variable-charstrings.otf");
        var tables = new SortedDictionary<uint, byte[]>();
        foreach (var tag in new[] { FontTags.Cmap, FontTags.Head, FontTags.Hhea, FontTags.Maxp, FontTags.Hmtx, FontTags.Os2, FontTags.Name, FontTags.Post, FontTags.Cff2 })
        {
            if (root.TryGetTable(tag, out var table))
            {
                tables[tag] = table.ToArray();
            }
        }

        // The advances are unsigned numbers of 16 bits
        BinaryPrimitives.WriteUInt16BigEndian(tables[FontTags.Hmtx], 40_000);
        var face = Assert.Single(FontLoader.Load(FontSubsetter.WriteSfnt(FontTags.OpenTypeCff, tables), root.Data.Environment));
        Assert.Equal(40_000, face.GetAdvanceWidth(0));

        var program = FontSubsetter.SubsetCff(face, Enumerable.Range(0, face.GlyphCount), "ABCDEF+Subset");

        // nominalWidthX is 32,768, and the width of the glyph is relative to it: 7,232
        Assert.True(program.AsSpan().IndexOf((ReadOnlySpan<byte>)[29, 0, 0, 0x80, 0, 21]) >= 0);
        Assert.True(program.AsSpan().IndexOf((ReadOnlySpan<byte>)[28, 0x1C, 0x40]) >= 0);
        tables.Remove(FontTags.Cff2);
        tables[FontTags.Cff] = program;
        var subset = Assert.Single(FontLoader.Load(FontSubsetter.WriteSfnt(FontTags.OpenTypeCff, tables), root.Data.Environment));
        Assert.Equal(face.GlyphCount, subset.GlyphCount);
    }

    [Theory]
    [InlineData("\u0603", false)]
    [InlineData("\u06DD", false)]
    [InlineData("\U000110BD", false)]
    [InlineData("\u200D", true)]
    [InlineData("\u200E", true)]
    public void AFormatCharacterThatIsShownNeedsAGlyph(string text, bool expected)
    {
        var font = PdfFont.Load(RepositoryPaths.Fonts / "noto-sans-cff/NotoSans-Regular.subset.otf");

        Assert.Equal(expected, font.CanEncode("a" + text));
    }

    private static FontFace LoadFace(string path) => FontLoader.Load(File.ReadAllBytes(RepositoryPaths.Fonts / path), new PooledFontEnvironment(FontResourceLimits.Default, 64 * 1024 * 1024))[0];

    [Fact]
    public void Example_TextMethods()
    {
        using var directory = TemporaryDirectory.Create();
        DrawReceipt(directory / "receipt.pdf");
        DrawTextStyles(directory / "styles.pdf");
        DrawParagraph(directory / "paragraph.pdf");
        DrawEmbeddedText(RepositoryPaths.Fonts / "noto-sans" / "NotoSans-Regular.subset.ttf", directory / "embedded.pdf");

        Assert.Equal("Corner Café\nCoffee 3.50 €\nCroissant 2.20 €\nOrange juice 4.10 €\nTotal 9.80 €", PdfDocument.Open(directory / "receipt.pdf").Pages[0].ExtractText());
        Assert.All(PdfDocument.Open(directory / "paragraph.pdf").Pages[0].ExtractText().Split('\n'), line => Assert.True(PdfFont.GetStandardFont(PdfStandardFont.TimesRoman).GetTextWidth(line, 12) <= 260));
        Assert.StartsWith("A text object shows several lines\nCharacter spacing", PdfDocument.Open(directory / "styles.pdf").Pages[0].ExtractText(), StringComparison.Ordinal);
        Assert.Equal("Efficient office\nWAVE AVATAR\nPrice: 12 € — tax included", PdfDocument.Open(directory / "embedded.pdf").Pages[0].ExtractText());
    }

#pragma warning disable xUnit1013 // An example of the documentation, called by DocumentationImageTests
    #region Pdf_DrawReceipt
    public static void DrawReceipt(string outputPath)
    {
        var regular = PdfFont.GetStandardFont(PdfStandardFont.Helvetica);
        var bold = PdfFont.GetStandardFont(PdfStandardFont.HelveticaBold);
        (string Name, decimal Price)[] items = [("Coffee", 3.50m), ("Croissant", 2.20m), ("Orange juice", 4.10m)];

        var document = new PdfDocument();
        var builder = document.Pages.Add(new PdfSize(220, 170)).CreateContentBuilder();

        // Centered: the text starts half its width before the center of the page
        var title = "Corner Café";
        builder.DrawText(title, bold, 16, (220 - bold.GetTextWidth(title, 16)) / 2, 140);

        // One line per item: the name at the left margin, the price aligned on the right margin
        var y = 110.0;
        foreach (var (name, price) in items)
        {
            var amount = price.ToString("0.00 €", CultureInfo.InvariantCulture);
            builder.DrawText(name, regular, 11, 20, y)
                .DrawText(amount, regular, 11, 200 - regular.GetTextWidth(amount, 11), y);
            y -= 18;
        }

        builder.SetLineWidth(0.5).MoveTo(20, y + 10).LineTo(200, y + 10).Stroke();
        var total = items.Sum(item => item.Price).ToString("0.00 €", CultureInfo.InvariantCulture);
        builder.DrawText("Total", bold, 12, 20, y - 8)
            .DrawText(total, bold, 12, 200 - bold.GetTextWidth(total, 12), y - 8);

        document.Save(outputPath);
    }
    #endregion
#pragma warning restore xUnit1013

#pragma warning disable xUnit1013 // An example of the documentation, called by DocumentationImageTests
    #region Pdf_DrawTextStyles
    public static void DrawTextStyles(string outputPath)
    {
        var font = PdfFont.GetStandardFont(PdfStandardFont.TimesRoman);
        var document = new PdfDocument();
        document.Pages.Add(new PdfSize(300, 170)).CreateContentBuilder()
            .BeginText()
            .SetFont(font, 14)
            .SetTextLeading(22) // the distance between two baselines
            .MoveTextPosition(20, 140) // the start of the first line
            .ShowText("A text object shows several lines")
            .SetCharacterSpacing(2).ShowTextOnNextLine("Character spacing").SetCharacterSpacing(0)
            .SetWordSpacing(10).ShowTextOnNextLine("Word spacing between words").SetWordSpacing(0)
            .SetHorizontalScaling(70).ShowTextOnNextLine("Horizontal scaling of 70%").SetHorizontalScaling(100)
            .MoveToNextLine().ShowText("E = mc").SetTextRise(6).SetFont(font, 9).ShowText("2").SetTextRise(0).SetFont(font, 14)
            .SetFont(font, 24).SetTextLeading(32).SetLineWidth(0.5).SetTextRenderingMode(PdfTextRenderingMode.Stroke).ShowTextOnNextLine("Outlined text")
            .EndText();

        document.Save(outputPath);
    }
    #endregion
#pragma warning restore xUnit1013

#pragma warning disable xUnit1013 // An example of the documentation, called by DocumentationImageTests
    #region Pdf_DrawParagraph
    public static void DrawParagraph(string outputPath)
    {
        var font = PdfFont.GetStandardFont(PdfStandardFont.TimesRoman);
        var text = "The content builder shows each text where it is told to. To fill a column, measure the words, and start a new line before the word that does not fit.";
        var fontSize = 12.0;
        var maxWidth = 260.0;

        var document = new PdfDocument();
        var builder = document.Pages.Add(new PdfSize(300, 80)).CreateContentBuilder()
            .BeginText()
            .SetFont(font, fontSize)
            .SetTextLeading(16)
            .MoveTextPosition(20, 55);

        var line = "";
        foreach (var word in text.Split(' '))
        {
            var candidate = line.Length == 0 ? word : line + " " + word;
            if (line.Length > 0 && font.GetTextWidth(candidate, fontSize) > maxWidth)
            {
                builder.ShowText(line).MoveToNextLine();
                line = word;
            }
            else
            {
                line = candidate;
            }
        }

        builder.ShowText(line).EndText();
        document.Save(outputPath);
    }
    #endregion
#pragma warning restore xUnit1013

#pragma warning disable xUnit1013 // An example of the documentation, called by DocumentationImageTests
    #region Pdf_DrawEmbeddedText
    public static void DrawEmbeddedText(string fontPath, string outputPath)
    {
        // A TrueType or OpenType font file: the document embeds the glyphs it shows
        var font = PdfFont.Load(fontPath);

        var document = new PdfDocument();
        document.Pages.Add(new PdfSize(300, 130)).CreateContentBuilder()
            .DrawText("Efficient office", font, 26, 15, 90) // the "ffi" and "ff" ligatures of the font
            .DrawText("WAVE AVATAR", font, 26, 15, 52) // kerning: the pairs "WA", "AV" and "TA" are tightened
            .SetFillRgb(0.4, 0.4, 0.4)
            .DrawText("Price: 12 € — tax included", font, 13, 15, 20);

        document.Save(outputPath);
    }
    #endregion
#pragma warning restore xUnit1013

    [Fact]
    public void Example_ChooseFont()
    {
        var fontPath = RepositoryPaths.Fonts / "noto-sans" / "NotoSans-Regular.subset.ttf";

        Assert.Equal("Helvetica", ChooseFont("Café", fontPath).PostScriptName);
        Assert.NotEqual("Helvetica", ChooseFont("Łódź", fontPath).PostScriptName);
    }

    private static PdfFont ChooseFont(string text, string fontPath)
    {
        #region Pdf_ChooseFont
        // A standard font shows the characters of WinAnsiEncoding (Latin-1, the euro sign, the typographic quotes...)
        var helvetica = PdfFont.GetStandardFont(PdfStandardFont.Helvetica);
        var font = helvetica.CanEncode(text) ? helvetica : PdfFont.Load(fontPath);
        #endregion

        return font;
    }
}
