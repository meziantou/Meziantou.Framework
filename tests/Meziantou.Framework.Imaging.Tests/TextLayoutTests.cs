using System.Buffers.Binary;
using Meziantou.Framework.Imaging.CorpusGenerator.Common;
using Meziantou.Framework.Imaging.Drawing;
using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.Imaging.TestHarness.Fixtures;
using Meziantou.Framework.Imaging.Typography;

namespace Meziantou.Framework.Imaging.Tests;

/// <summary>
/// Paragraph layout: lines, wrapping, hyphenation, alignment, direction, styles, decorations and trimming. The font is
/// the boxes font of Common/FontSamples.cs at 16 pixels per em, where everything is a whole number of pixels: A
/// advances by 16 pixels and is drawn from 2 to 14, B advances by 8 (1 to 7), C by 12 (0 to 12), a space and a hyphen
/// by 8; the ascent is 13 pixels and the descent 3, so a line is 16 pixels tall with its baseline at 13. The pair A B is
/// kerned by -2 pixels and B A by +1.
/// </summary>
public sealed class TextLayoutTests
{
    private static readonly SolidBrush White = new(new Rgba32(255, 255, 255));
    private static readonly SolidBrush Red = new(new Rgba32(255, 0, 0));
    private static readonly SolidBrush Blue = new(new Rgba32(0, 0, 255));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Font Boxes { get; } = FontTestSupport.Load(FontSamples.Boxes());

    /// <summary>
    /// The boxes font with a few more characters: the Hebrew letters alef, bet and gimel drawn as C, A and B, the
    /// parentheses as B and C, and the period as the hyphen.
    /// </summary>
    private static Font Extended { get; } = CreateExtended();

    /// <summary>
    /// The boxes font with characters that are upright in a vertical line: the ideographs one, two and three drawn as
    /// A, B and C, and the ideographic comma as the hyphen. The left corner bracket, drawn as B, is upright only with
    /// a vertical form, which the font does not have. The Hebrew letters alef and bet are drawn as C and A. The font
    /// has no vertical metrics: an upright glyph advances by the ascent and the descent, 16 pixels, and is centered
    /// in that advance and on its line.
    /// </summary>
    private static Font Ideographs { get; } = CreateIdeographs();

    private static TextStyle Style { get; } = new(Boxes, 16);

    private static Font CreateIdeographs(Action<FontBuilder>? configure = null)
    {
        var builder = FontSamples.Boxes();
        builder.CharacterMap[0x4E00] = FontSamples.BoxA;
        builder.CharacterMap[0x4E8C] = FontSamples.BoxB;
        builder.CharacterMap[0x4E09] = FontSamples.BoxC;
        builder.CharacterMap[0x3001] = FontSamples.HyphenGlyph;
        builder.CharacterMap[0x300C] = FontSamples.BoxB;
        builder.CharacterMap[0x05D0] = FontSamples.BoxC;
        builder.CharacterMap[0x05D1] = FontSamples.BoxA;
        configure?.Invoke(builder);
        return FontTestSupport.Load(builder);
    }

    [Fact]
    public void AControlCharacterOfAWrappedLineIsLaidOutWhenTheGlyphsOfTheParagraphAreCompacted()
    {
        // A control character is an item without glyph. Wrapping shapes the items of a line again, and once the former
        // glyphs are most of the list, it is compacted: the start of an item without glyph must stay within it. The
        // synthetic bold changes the widths, so that the lines are broken where the list is compacted.
        var font = Font.Load(FixtureRoot.GetDirectory() / "fonts" / "noto-sans" / "NotoSans-Regular.subset.ttf");
        var horizontal = TextLayout.Create("\u00C0la carte: \u0001\uDCF22!", new TextStyle(font, 35.125) { Synthesis = FontSynthesis.Bold }, new TextLayoutOptions { MaxWidth = 160 });
        var vertical = TextLayout.Create("\u00C00li certe:fi \u0001\uFFFD2", new TextStyle(font, 28.75) { Synthesis = FontSynthesis.Bold }, new TextLayoutOptions { WritingMode = TextWritingMode.VerticalRightToLeft, MaxHeight = 160 });
        foreach (var (layout, length) in new[] { (horizontal, 15), (vertical, 17) })
        {
            Assert.True(layout.LineCount > 1);
            Assert.Equal(length, layout.Lines.Sum(line => line.Length));
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void KeepingTheGlyphsOfThePartsOfACutTextGivesTheLayoutShapingThemAgainGives()
    {
        // A line break cuts the text, and the layout keeps the glyphs of each part where shaping does not depend on the
        // text on the other side. Shaping each part again must give the same layout, whatever the script, the box and
        // the options.
        var fonts = FixtureRoot.GetDirectory() / "fonts";
        var latin = "The quick brown fox jumps over the lazy dog. A file of affine flowers: office, waffle, \"Avatar\", To, Wa, 1/2 and 3/4. ";
        var scripts = new (string Font, string Text)[]
        {
            ("noto-sans/NotoSans-Regular.subset.ttf", latin),
            ("noto-naskh-arabic/NotoNaskhArabic-Regular.subset.ttf", "\u0628\u0633\u0645 \u0627\u0644\u0644\u0647 \u0627\u0644\u0631\u062D\u0645\u0646 \u0627\u0644\u0631\u062D\u064A\u0645. \u0627\u0644\u0633\u0644\u0627\u0645 \u0639\u0644\u064A\u0643\u0645 \u0648\u0631\u062D\u0645\u0629 \u0627\u0644\u0644\u0647 123. "),
            ("noto-sans-devanagari/NotoSansDevanagari-Regular.ttf", "\u092F\u0942\u0928\u093F\u0915\u094B\u0921 \u092A\u094D\u0930\u0924\u094D\u092F\u0947\u0915 \u0905\u0915\u094D\u0937\u0930 \u0915\u0947 \u0932\u093F\u090F \u090F\u0915 \u0935\u093F\u0936\u0947\u0937 \u0938\u0902\u0916\u094D\u092F\u093E \u092A\u094D\u0930\u0926\u093E\u0928 \u0915\u0930\u0924\u093E \u0939\u0948\u0964 "),
            ("noto-serif-tibetan/NotoSerifTibetan-Regular.ttf", "\u0F56\u0F7C\u0F51\u0F0B\u0F66\u0F90\u0F51\u0F0B\u0F53\u0F72\u0F0B\u0F56\u0F7C\u0F51\u0F0B\u0F62\u0F72\u0F42\u0F66\u0F0B\u0F40\u0FB1\u0F72\u0F0B\u0F66\u0F90\u0F51\u0F0B\u0F61\u0F72\u0F42\u0F0B\u0F61\u0F72\u0F53\u0F0D \u0F66\u0F92\u0FB2\u0F74\u0F56\u0F0B\u0F58\u0F50\u0F60\u0F0B\u0F51\u0F44\u0F0B\u0F62\u0F92\u0FB1\u0F74\u0F51\u0F0B\u0F66\u0FA1\u0F7A\u0F0B\u0F66\u0FA3\u0F0B\u0F5A\u0F7C\u0F42\u0F66\u0F0B\u0F61\u0F7C\u0F51\u0F0D "),
            ("noto-sans-thai/NotoSansThai-Regular.ttf", "\u0E20\u0E32\u0E29\u0E32\u0E44\u0E17\u0E22\u0E40\u0E1B\u0E47\u0E19\u0E20\u0E32\u0E29\u0E32\u0E17\u0E35\u0E48\u0E21\u0E35\u0E27\u0E23\u0E23\u0E13\u0E22\u0E38\u0E01\u0E15\u0E4C \u0E01\u0E33\u0E25\u0E31\u0E07\u0E43\u0E08 \u0E19\u0E49\u0E33\u0E41\u0E02\u0E47\u0E07 "),
            ("noto-sans-hebrew/NotoSansHebrew-Regular.ttf", "\u05E9\u05B8\u05C1\u05DC\u05D5\u05B9\u05DD \u05E2\u05D5\u05B9\u05DC\u05B8\u05DD 2024 \u05D1\u05BC\u05B0\u05E8\u05B5\u05D0\u05E9\u05B4\u05C1\u05D9\u05EA \u05D1\u05BC\u05B8\u05E8\u05B8\u05D0 abc. "),
            ("noto-sans-myanmar/NotoSansMyanmar-Regular.ttf", "\u1019\u103C\u1014\u103A\u1019\u102C\u1018\u102C\u101E\u102C \u1000\u103B\u1031\u1038\u1007\u1030\u1038\u1010\u1004\u103A\u1015\u102B\u1010\u101A\u103A\u104B "),
            ("noto-sans-khmer/NotoSansKhmer-Regular.ttf", "\u1797\u17B6\u179F\u17B6\u1781\u17D2\u1798\u17C2\u179A \u179F\u17BC\u1798\u17A2\u179A\u1782\u17BB\u178E\u17D4 "),
        };

        var hyphenator = Hyphenator.Parse("a1 e1 i1 o1 u1 1th 1ff", options: new HyphenatorOptions { LeftHyphenMin = 2, RightHyphenMin = 2 });
        var random = new Random(2611);
        foreach (var (file, sentence) in scripts)
        {
            var font = Font.Load(fonts / file);
            var text = string.Concat(Enumerable.Repeat(sentence, 6));
            var plain = new TextStyle(font, 16);
            var variants = new TextStyle[]
            {
                plain,
                new(font, 14) { LetterSpacing = 1.5, WordSpacing = 2, Synthesis = FontSynthesis.Bold | FontSynthesis.Oblique, Hyphenator = hyphenator },
                new(font, 18) { Decorations = TextDecorations.Underline },
            };

            for (var iteration = 0; iteration < 24; iteration++)
            {
                var style = variants[iteration % variants.Length];

                // A vertical layout wraps its lines at the height of its box.
                var length = random.Next(4) switch
                {
                    0 => 60,
                    1 => random.Next(80, 200),
                    2 => random.Next(200, 500),
                    _ => 480,
                };
                var isVertical = random.Next(6) == 0;
                var options = new TextLayoutOptions
                {
                    MaxWidth = isVertical ? double.PositiveInfinity : length,
                    MaxHeight = isVertical ? length : double.PositiveInfinity,
                    Alignment = random.Next(2) == 0 ? TextAlignment.Justify : TextAlignment.Start,
                    LineBreakStrategy = random.Next(3) == 0 ? TextLineBreakStrategy.Optimal : TextLineBreakStrategy.Greedy,
                    Hyphenation = random.Next(2) == 0 ? TextHyphenation.Automatic : TextHyphenation.Manual,
                    Trimming = random.Next(4) == 0 ? TextTrimming.Character : TextTrimming.None,
                    MaxLines = random.Next(4) == 0 ? 3 : int.MaxValue,
                    FirstLineIndent = random.Next(3) == 0 ? -20 : 0,
                    WritingMode = isVertical ? TextWritingMode.VerticalRightToLeft : TextWritingMode.Horizontal,
                };

                // Some words of a rich text have another style: their items are shaped apart.
                TextSpan[] spans;
                if (iteration % 4 == 3)
                {
                    var builder = new RichTextBuilder();
                    var words = text.Split(' ');
                    for (var i = 0; i < words.Length; i++)
                    {
                        builder.Append(i == 0 ? words[i] : " " + words[i], i % 7 == 6 ? variants[1] : i % 5 == 4 ? variants[2] : plain);
                    }

                    spans = builder.Build().SpanList.ToArray();
                }
                else
                {
                    spans = [new TextSpan(0, text.Length, style)];
                }

                var kept = TextLayoutEngine.Create(text, spans, options, 1, options.MaxWidth, options.MaxHeight);
                var shaped = TextLayoutEngine.Create(text, spans, options, 1, options.MaxWidth, options.MaxHeight, reusesShapedGlyphs: false);
                AssertSameLayout(shaped, kept);
            }
        }

        static void AssertSameLayout(TextLayoutData expected, TextLayoutData actual)
        {
            Assert.NotEmpty(expected.Lines);
            Assert.Equal(expected.Lines, actual.Lines);
            Assert.Equal(expected.Glyphs, actual.Glyphs);
            Assert.Equal(expected.Positions, actual.Positions);
            Assert.Equal(expected.Anchors, actual.Anchors);
            Assert.Equal(expected.Runs, actual.Runs);
            Assert.Equal(expected.Fonts, actual.Fonts);
            Assert.Equal(expected.Brushes, actual.Brushes);
            Assert.Equal(expected.Decorations, actual.Decorations);
            Assert.Equal(expected.Backgrounds, actual.Backgrounds);
            Assert.Equal(expected.HitBoxes, actual.HitBoxes);
            Assert.Equal(expected.HitBoxStarts, actual.HitBoxStarts);
            Assert.Equal(expected.CharacterBoundaries, actual.CharacterBoundaries);
            Assert.Equal(expected.Width, actual.Width);
            Assert.Equal(expected.Height, actual.Height);
            Assert.Equal(expected.IsTruncated, actual.IsTruncated);
            Assert.Equal(expected.HasMissingGlyphs, actual.HasMissingGlyphs);
            Assert.Equal(expected.Vertical?.Lines, actual.Vertical?.Lines);
            Assert.Equal(expected.Vertical?.LineRights, actual.Vertical?.LineRights);
        }
    }

    [Fact]
    public void HintingIsOffByDefault()
    {
        Assert.Equal(TextHinting.None, TextLayoutOptions.Default.Hinting);
        Assert.Throws<ArgumentOutOfRangeException>(() => new TextLayoutOptions { Hinting = (TextHinting)3 });

        // A font without instructions, at a size where everything is a whole number of pixels, is not changed.
        foreach (var hinting in (TextHinting[])[TextHinting.Light, TextHinting.Full])
        {
            var hinted = TextLayout.Create("ABC", new TextStyle(Boxes, 16), new TextLayoutOptions { Hinting = hinting });
            var unhinted = TextLayout.Create("ABC", new TextStyle(Boxes, 16));
            Assert.Equal(unhinted.Width, hinted.Width);
            Assert.Equal(unhinted.InkBounds, hinted.InkBounds);
        }
    }

    [Theory]
    [InlineData("DroidSans")]
    [InlineData("OpenSans-Regular")]
    [InlineData("Roboto-Regular")]
    public void FullHintingPlacesTheGlyphsOnWholePixels(string name)
    {
        var font = Font.Load(HintedFontPath(name));
        for (var size = 9; size <= 16; size++)
        {
            const string Text = "Hamburgefonstiv AVATAR 0123";
            var layout = TextLayout.Create(Text, new TextStyle(font, size), new TextLayoutOptions { Hinting = TextHinting.Full, Alignment = TextAlignment.Center, MaxWidth = 333.3 });

            // The advances are whole pixels, the lines start on a whole pixel and the baselines are on whole pixels:
            // every caret is on the grid.
            Assert.Equal(Math.Round(layout.Lines[0].Width, MidpointRounding.AwayFromZero), layout.Lines[0].Width);
            for (var i = 0; i <= Text.Length; i++)
            {
                var caret = layout.GetCaretRectangle(i);
                Assert.Equal(Math.Round(caret.X, MidpointRounding.AwayFromZero), caret.X);
            }

            // What is measured is what is drawn: the path of the layout fills the pixels the layout fills.
            Assert.Equal(Render(layout, path: false), Render(layout, path: true));
        }

        static int[] Render(TextLayout layout, bool path)
        {
            using var image = new Image<Gray8>(340, 24, new Gray8(0));
            image.Draw(canvas =>
            {
                if (path)
                {
                    canvas.Fill(White, layout.ToPath(new PointD(2, 2)));
                }
                else
                {
                    canvas.FillText(White, layout, new PointD(2, 2));
                }
            }, Ct);
            return DrawingTestSupport.ReadSamples(image.Frames[0]);
        }
    }

    [Fact]
    public void LightHintingOnlyMovesTheOutlinesVertically()
    {
        var font = Font.Load(HintedFontPath("OpenSans-Regular"));
        for (var size = 10; size <= 16; size++)
        {
            var unhinted = TextLayout.Create("Hamburgefonstiv", new TextStyle(font, size));
            var light = TextLayout.Create("Hamburgefonstiv", new TextStyle(font, size), new TextLayoutOptions { Hinting = TextHinting.Light });
            Assert.Equal(unhinted.Width, light.Width);
            Assert.Equal(unhinted.InkBounds.Left, light.InkBounds.Left);
            Assert.Equal(unhinted.InkBounds.Right, light.InkBounds.Right);

            // The top of H (the cap height) and the baseline are on whole pixels.
            var capital = TextLayout.Create("H", new TextStyle(font, size + 0.3), new TextLayoutOptions { Hinting = TextHinting.Light });
            Assert.Equal(Math.Round(capital.InkBounds.Top, MidpointRounding.AwayFromZero), capital.InkBounds.Top, 1e-9);
            Assert.Equal(Math.Round(capital.InkBounds.Bottom, MidpointRounding.AwayFromZero), capital.InkBounds.Bottom, 1e-9);
        }
    }

    [Theory]
    [InlineData("DroidSans")]
    [InlineData("OpenSans-Regular")]
    [InlineData("Roboto-Regular")]
    public void HintingMakesSmallTextSharper(string name)
    {
        // The horizontal edges (the baseline, the x-height, the horizontal stems) are sharper at every size with light
        // hinting, and on average with the instructions of the font, which also fit the vertical edges.
        var font = Font.Load(HintedFontPath(name));
        var none = 0.0;
        var full = 0.0;
        for (var size = 10; size <= 16; size++)
        {
            var unhinted = MeasureContrast(font, size, TextHinting.None, vertical: true);
            Assert.True(MeasureContrast(font, size, TextHinting.Light, vertical: true) > unhinted * 1.02, $"{size} px");
            none += unhinted;
            full += MeasureContrast(font, size, TextHinting.Full, vertical: true);
        }

        Assert.True(full > none * 1.05);
    }

    [Theory]
    [InlineData("DroidSans", TextOrientation.Mixed)]
    [InlineData("OpenSans-Regular", TextOrientation.Mixed)]
    [InlineData("DroidSans", TextOrientation.Upright)]
    [InlineData("Roboto-Regular", TextOrientation.Upright)]
    public void VerticalTextIsHinted(string name, TextOrientation orientation)
    {
        // Latin letters are on their side in a mixed vertical line: the y axis of their outlines, which light hinting
        // fits, is across the column, along the x axis of the image. Upright, it is down the column.
        var font = Font.Load(HintedFontPath(name));
        var isUpright = orientation == TextOrientation.Upright;
        for (var size = 10; size <= 16; size++)
        {
            var unhinted = MeasureContrast(font, size, VerticalOptions(TextHinting.None), vertical: isUpright);
            Assert.True(MeasureContrast(font, size, VerticalOptions(TextHinting.Light), vertical: isUpright) > unhinted * 1.02, $"{size} px");

            // Light hinting does not move the glyphs along the column when they are on their side.
            var none = TextLayout.Create("Hamburgefonstiv", new TextStyle(font, size), VerticalOptions(TextHinting.None));
            var light = TextLayout.Create("Hamburgefonstiv", new TextStyle(font, size), VerticalOptions(TextHinting.Light));
            Assert.Equal(none.Height, light.Height);
            if (!isUpright)
            {
                Assert.Equal(none.InkBounds.Top, light.InkBounds.Top);
            }

            // With the instructions of the font, the advances are whole pixels down the column, and the column starts
            // on a whole pixel: every caret is on the grid.
            const string Text = "Hamburgefonstiv AVATAR 0123";
            var full = TextLayout.Create(Text, new TextStyle(font, size), new TextLayoutOptions { WritingMode = TextWritingMode.VerticalRightToLeft, Orientation = orientation, Hinting = TextHinting.Full, Alignment = TextAlignment.Center, MaxHeight = 333.3 });
            for (var i = 0; i <= Text.Length; i++)
            {
                var caret = full.GetCaretRectangle(i);
                Assert.Equal(Math.Round(caret.Y, MidpointRounding.AwayFromZero), caret.Y);
            }
        }

        TextLayoutOptions VerticalOptions(TextHinting hinting) => new() { WritingMode = TextWritingMode.VerticalRightToLeft, Orientation = orientation, Hinting = hinting };
    }

    internal static double MeasureContrast(Font font, double size, TextHinting hinting, bool vertical)
        => MeasureContrast(font, size, new TextLayoutOptions { Hinting = hinting }, vertical);

    /// <summary>
    /// Gets how sharp the edges of a text are along an axis: the sum of the differences between neighbor pixels across
    /// that axis, divided by the sum of the coverage. Edges across pixels are spread over two pixels of smaller
    /// differences; the coverage of the text hardly depends on hinting.
    /// </summary>
    internal static double MeasureContrast(Font font, double size, TextLayoutOptions options, bool vertical)
    {
        var layout = TextLayout.Create("Hamburgefonstiv quickly jumps over 0123456789", new TextStyle(font, size), options);
        var width = (int)layout.Width + 4;
        var height = (int)layout.Height + 4;
        using var image = new Image<Gray8>(width, height, new Gray8(0));
        image.Draw(canvas => canvas.FillText(White, layout, new PointD(2, 2)), Ct);
        var samples = DrawingTestSupport.ReadSamples(image.Frames[0]);
        long variation = 0;
        long coverage = 0;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var sample = samples[(y * width) + x];
                coverage += sample;
                if (vertical && y > 0)
                {
                    variation += Math.Abs(sample - samples[((y - 1) * width) + x]);
                }
                else if (!vertical && x > 0)
                {
                    variation += Math.Abs(sample - samples[(y * width) + x - 1]);
                }
            }
        }

        return (double)variation / coverage;
    }

    private static FullPath HintedFontPath(string name) => FixtureRoot.GetDirectory() / "font-suites" / "truetype-hinting" / (name + ".subset.ttf");

    private static Font CreateExtended()
    {
        var builder = FontSamples.Boxes();
        builder.CharacterMap[0x05D0] = FontSamples.BoxC;
        builder.CharacterMap[0x05D1] = FontSamples.BoxA;
        builder.CharacterMap[0x05D2] = FontSamples.BoxB;
        builder.CharacterMap['('] = FontSamples.BoxB;
        builder.CharacterMap[')'] = FontSamples.BoxC;
        builder.CharacterMap['.'] = FontSamples.HyphenGlyph;
        builder.KerningPairs.Clear();
        return FontTestSupport.Load(builder);
    }

    [Fact]
    public void LinesAreWrappedAtTheWidthOfTheLayout()
    {
        // "AA " is 40 pixels and "AA AA" 72: each line holds one word. The space that ends a wrapped line hangs.
        var layout = TextLayout.Create("AA AA AA", Style, new TextLayoutOptions { MaxWidth = 40 });
        Assert.Equal(3, layout.LineCount);
        Assert.Equal(32, layout.Width);
        Assert.Equal(48, layout.Height);
        Assert.Equal(13, layout.Baseline);
        Assert.False(layout.IsTruncated);
        Assert.Equal(
            new[] { new TextLine(0, 3, 0, 0, 32, 16, 13, false), new TextLine(3, 3, 0, 16, 32, 16, 13, false), new TextLine(6, 2, 0, 32, 32, 16, 13, false) },
            layout.Lines);
        AssertRectangles(layout, new PointD(0, 0), A(0, 0), A(16, 0), A(0, 16), A(16, 16), A(0, 32), A(16, 32));

        // A line that fits exactly is not broken; one pixel less and it is.
        Assert.Equal(1, TextLayout.Create("AA AA", Style, new TextLayoutOptions { MaxWidth = 72 }).LineCount);
        Assert.Equal(2, TextLayout.Create("AA AA", Style, new TextLayoutOptions { MaxWidth = 71 }).LineCount);

        // Without wrapping, and without width, lines only break where the text says.
        layout = TextLayout.Create("AA AA\nA", Style, new TextLayoutOptions { MaxWidth = 40, Wrapping = TextWrapping.NoWrap });
        Assert.Equal(2, layout.LineCount);
        Assert.Equal(72, layout.Width);
        Assert.Equal(new TextLine(0, 6, 0, 0, 72, 16, 13, false), layout.Lines[0]);
        Assert.Equal(new TextLine(6, 1, 0, 16, 16, 16, 13, false), layout.Lines[1]);
        Assert.Equal(2, TextLayout.Create("AA AA\nA", Style).LineCount);

        // The spaces that end a paragraph are part of its width: only the spaces of a wrapped line hang.
        Assert.Equal(40, TextLayout.Create("AA ", Style, new TextLayoutOptions { MaxWidth = 100 }).Width);
        Assert.Equal(32, TextLayout.Create("AA   AA", Style, new TextLayoutOptions { MaxWidth = 40 }).Width);
    }

    [Fact]
    public void TheTabulationsThatEndAWrappedLineHang()
    {
        // "A B" is 32 pixels, a tabulation stop every 32 pixels: the tabulation after it goes to 64 pixels, more than
        // the width, but it hangs like a space, so the line still ends after it.
        var options = new TextLayoutOptions { MaxWidth = 40, TabSize = 4 };
        var layout = TextLayout.Create("A B\tCCC", Style, options);
        Assert.Equal(
            new[] { new TextLine(0, 4, 0, 0, 32, 16, 13, false), new TextLine(4, 3, 0, 16, 36, 16, 13, false) },
            layout.Lines);

        // Several tabulations, and tabulations mixed with spaces, hang together.
        layout = TextLayout.Create("A B\t\tCCC", Style, options);
        Assert.Equal(
            new[] { new TextLine(0, 5, 0, 0, 32, 16, 13, false), new TextLine(5, 3, 0, 16, 36, 16, 13, false) },
            layout.Lines);
        layout = TextLayout.Create("A B \tCCC", Style, options);
        Assert.Equal(
            new[] { new TextLine(0, 5, 0, 0, 32, 16, 13, false), new TextLine(5, 3, 0, 16, 36, 16, 13, false) },
            layout.Lines);
        layout = TextLayout.Create("A B\t CCC", Style, options);
        Assert.Equal(
            new[] { new TextLine(0, 5, 0, 0, 32, 16, 13, false), new TextLine(5, 3, 0, 16, 36, 16, 13, false) },
            layout.Lines);

        // A tabulation inside the line counts in its width: "A\tB" is 40 pixels, and the B goes to the next line.
        layout = TextLayout.Create("A\tB B", Style, new TextLayoutOptions { MaxWidth = 40, TabSize = 4 });
        Assert.Equal(
            new[] { new TextLine(0, 4, 0, 0, 40, 16, 13, false), new TextLine(4, 1, 0, 16, 8, 16, 13, false) },
            layout.Lines);

        // A line that is cut before an ellipsis also ends after the tabulation: "A B" and the ellipsis are 40 pixels.
        layout = TextLayout.Create("A B\tCCC", new TextStyle(Extended, 16), new TextLayoutOptions { MaxWidth = 44, TabSize = 4, Wrapping = TextWrapping.NoWrap, Trimming = TextTrimming.Word, Ellipsis = "B" });
        Assert.True(layout.IsTruncated);
        AssertRectangles(layout, new PointD(0, 0), A(0, 0), B(24, 0), B(32, 0));
    }

    [Fact]
    public void AWordThatIsTooWideOverflowsOrIsCut()
    {
        // Four A are 64 pixels. By default a word is not cut; it can be, where no other break is possible.
        var layout = TextLayout.Create("AAAA", Style, new TextLayoutOptions { MaxWidth = 40 });
        Assert.Equal(1, layout.LineCount);
        Assert.Equal(64, layout.Width);

        layout = TextLayout.Create("AAAA", Style, new TextLayoutOptions { MaxWidth = 40, OverflowWrap = TextOverflowWrap.Anywhere });
        Assert.Equal(2, layout.LineCount);
        Assert.Equal(new TextLine(0, 2, 0, 0, 32, 16, 13, false), layout.Lines[0]);
        Assert.Equal(new TextLine(2, 2, 0, 16, 32, 16, 13, false), layout.Lines[1]);

        // A line has at least one character, however narrow the layout.
        layout = TextLayout.Create("AAA", Style, new TextLayoutOptions { MaxWidth = 1, OverflowWrap = TextOverflowWrap.Anywhere });
        Assert.Equal(3, layout.LineCount);

        // A word that fits is still kept whole: it goes to the next line.
        layout = TextLayout.Create("B AAA", Style, new TextLayoutOptions { MaxWidth = 50, OverflowWrap = TextOverflowWrap.Anywhere });
        Assert.Equal(new TextLine(0, 2, 0, 0, 8, 16, 13, false), layout.Lines[0]);
        Assert.Equal(new TextLine(2, 3, 0, 16, 48, 16, 13, false), layout.Lines[1]);

        // Breaking between any two letters is also a rule of line breaking.
        Assert.Equal(2, TextLayout.Create("AAAA", Style, new TextLayoutOptions { MaxWidth = 40, WordBreak = TextWordBreak.BreakAll }).LineCount);
    }

    [Fact]
    public void AWordIsHyphenatedAtASoftHyphen()
    {
        // "AA", a soft hyphen, "AA": 64 pixels. Cut at the soft hyphen, the first line ends with a hyphen of 8 pixels.
        const string Text = "AA\u00ADAA";
        var layout = TextLayout.Create(Text, Style, new TextLayoutOptions { MaxWidth = 44 });
        Assert.Equal(2, layout.LineCount);
        Assert.Equal(new TextLine(0, 3, 0, 0, 40, 16, 13, false), layout.Lines[0]);
        Assert.Equal(new TextLine(3, 2, 0, 16, 32, 16, 13, false), layout.Lines[1]);
        AssertRectangles(layout, new PointD(0, 0), A(0, 0), A(16, 0), Hyphen(32, 0), A(0, 16), A(16, 16));

        // The hyphen must fit too. A soft hyphen where the line is not cut draws nothing.
        Assert.Equal(1, TextLayout.Create(Text, Style, new TextLayoutOptions { MaxWidth = 39 }).LineCount);
        layout = TextLayout.Create(Text, Style, new TextLayoutOptions { MaxWidth = 100 });
        Assert.Equal(64, layout.Width);
        AssertRectangles(layout, new PointD(0, 0), A(0, 0), A(16, 0), A(32, 0), A(48, 0));

        // Hyphenation can be turned off, and the hyphen can be another text.
        Assert.Equal(1, TextLayout.Create(Text, Style, new TextLayoutOptions { MaxWidth = 44, Hyphenation = TextHyphenation.None }).LineCount);
        layout = TextLayout.Create(Text, Style, new TextLayoutOptions { MaxWidth = 44, HyphenCharacter = "B" });
        AssertRectangles(layout, new PointD(0, 0), A(0, 0), A(16, 0), B(30, 0), A(0, 16), A(16, 16));
    }

    [Fact]
    public void AWordIsHyphenatedByThePatternsOfItsStyle()
    {
        // Patterns that allow a break between any two letters, at least one letter from each end of the word.
        var hyphenator = Hyphenator.Parse("a1a", options: new HyphenatorOptions { LeftHyphenMin = 1, RightHyphenMin = 1 });
        var style = new TextStyle(Boxes, 16) { Hyphenator = hyphenator };
        var options = new TextLayoutOptions { MaxWidth = 60, Hyphenation = TextHyphenation.Automatic };

        // Six A are 96 pixels. Three A and a hyphen are 56 pixels, four are 72: the word is cut after the third.
        var layout = TextLayout.Create("AAAAAA", style, options);
        Assert.Equal(2, layout.LineCount);
        Assert.Equal(new TextLine(0, 3, 0, 0, 56, 16, 13, false), layout.Lines[0]);
        Assert.Equal(new TextLine(3, 3, 0, 16, 48, 16, 13, false), layout.Lines[1]);
        AssertRectangles(layout, new PointD(0, 0), A(0, 0), A(16, 0), A(32, 0), Hyphen(48, 0), A(0, 16), A(16, 16), A(32, 16));

        // After a word that fits: "B " is 16 pixels, and 44 are left for two A and a hyphen.
        layout = TextLayout.Create("B AAAA", style, options);
        Assert.Equal(new TextLine(0, 4, 0, 0, 56, 16, 13, false), layout.Lines[0]);
        Assert.Equal(new TextLine(4, 2, 0, 16, 32, 16, 13, false), layout.Lines[1]);

        // Not without patterns, and not unless the layout asks for it.
        Assert.Equal(1, TextLayout.Create("AAAAAA", Style, options).LineCount);
        Assert.Equal(1, TextLayout.Create("AAAAAA", style, new TextLayoutOptions { MaxWidth = 60 }).LineCount);

        // Not a capitalized word when the hyphenator says so, with each strategy.
        var properNouns = new TextStyle(Boxes, 16) { Hyphenator = Hyphenator.Parse("a1a", options: new HyphenatorOptions { LeftHyphenMin = 1, RightHyphenMin = 1, HyphenatesCapitalizedWords = false }) };
        foreach (var strategy in Enum.GetValues<TextLineBreakStrategy>())
        {
            var strategyOptions = new TextLayoutOptions { MaxWidth = 60, Hyphenation = TextHyphenation.Automatic, LineBreakStrategy = strategy };
            Assert.Equal(1, TextLayout.Create("AAAAAA", properNouns, strategyOptions).LineCount);
            Assert.Equal(2, TextLayout.Create("AAAAAA", style, strategyOptions).LineCount);
        }
    }

    [Fact]
    public void AWordNarrowedByANegativeSpacingStaysOnItsLine()
    {
        // The last A of the word has a letter spacing of -40: the word is 24 pixels wide, though its first three letters
        // are 48. The line is measured to the end of the word, not to where it is first wider than the room.
        var narrowed = new TextStyle(Boxes, 16) { LetterSpacing = -40 };
        var text = new RichTextBuilder().Append("B AAA", Style).Append("A", narrowed).Build();
        foreach (var hyphenation in new[] { TextHyphenation.None, TextHyphenation.Automatic })
        {
            var layout = TextLayout.Create(text, new TextLayoutOptions { MaxWidth = 50, Hyphenation = hyphenation });
            Assert.Equal(1, layout.LineCount);
            Assert.True(layout.Width <= 50, $"{layout.Width}");
        }
    }

    [Fact]
    public void AWordCutAnywhereIsMeasuredLineByLine()
    {
        // A word of 300,000 A without any opportunity to break, cut where a line is full: each line is measured up to
        // where it is full, not to the end of the word, so the layout takes time in proportion to the text
        const int Length = 300_000;
        var layout = TextLayout.Create(new string('A', Length), Style, new TextLayoutOptions { MaxWidth = 160, OverflowWrap = TextOverflowWrap.Anywhere });
        Assert.Equal(Length / 10, layout.LineCount);
        Assert.Equal(new TextLine(0, 10, 0, 0, 160, 16, 13, false), layout.Lines[0]);
        Assert.Equal(new TextLine(Length - 10, 10, 0, 16 * ((Length / 10) - 1), 160, 16, 13, false), layout.Lines[^1]);
    }

    [Fact]
    public void WordsJoinedByNoBreakSpacesAreHyphenatedLineByLine()
    {
        // 5,000 words of six A joined by no-break spaces: no opportunity to break before the end of the paragraph. Each
        // line is measured up to where it is full, not to the end of the paragraph, and each word is cut after its
        // third A, as a word alone is.
        const int Count = 5_000;
        var hyphenator = Hyphenator.Parse("a1a", options: new HyphenatorOptions { LeftHyphenMin = 1, RightHyphenMin = 1 });
        var style = new TextStyle(Boxes, 16) { Hyphenator = hyphenator };
        var options = new TextLayoutOptions { MaxWidth = 60, Hyphenation = TextHyphenation.Automatic };
        var layout = TextLayout.Create(string.Join('\u00A0', Enumerable.Repeat("AAAAAA", Count)), style, options);
        Assert.Equal(new TextLine(0, 3, 0, 0, 56, 16, 13, false), layout.Lines[0]);
        Assert.True(layout.LineCount >= 2 * Count, $"{layout.LineCount} lines");
        Assert.All(layout.Lines, line => Assert.True(line.Width <= 60, $"{line.Start}: {line.Width}"));
    }

    [Fact]
    public void TextWithoutSpacesIsBrokenBetweenTheWordsOfADictionary()
    {
        // Six Thai consonants, each drawn as a box of 16 pixels: ko kai, kho khai, kho khuat, kho khwai, kho khon and
        // kho rakhang. The dictionary has the words made of the first two, of the next three and of the last one.
        var builder = FontSamples.Boxes();
        for (var character = 0x0E01; character <= 0x0E06; character++)
        {
            builder.CharacterMap[character] = FontSamples.BoxA;
        }

        var style = new TextStyle(FontTestSupport.Load(builder), 16);
        const string Text = "\u0E01\u0E02\u0E03\u0E04\u0E05\u0E06";
        var dictionary = LineBreakDictionary.Parse("\u0E01\u0E02\n\u0E03\u0E04\u0E05\n\u0E06\n");

        // With a dictionary without words, the text has no place to break at: it overflows, or is cut anywhere.
        var empty = LineBreakDictionary.Parse("");
        Assert.Equal(1, TextLayout.Create(Text, style, new TextLayoutOptions { MaxWidth = 50, LineBreakDictionary = empty }).LineCount);
        Assert.Equal(2, TextLayout.Create(Text, style, new TextLayoutOptions { MaxWidth = 50, LineBreakDictionary = empty, OverflowWrap = TextOverflowWrap.Anywhere }).LineCount);

        // With it, a line ends before a word: two words do not fit 50 pixels, a word of three letters fits.
        var layout = TextLayout.Create(Text, style, new TextLayoutOptions { MaxWidth = 50, LineBreakDictionary = dictionary });
        Assert.Equal(3, layout.LineCount);
        Assert.Equal((0, 2), (layout.Lines[0].Start, layout.Lines[0].Length));
        Assert.Equal((2, 3), (layout.Lines[1].Start, layout.Lines[1].Length));
        Assert.Equal((5, 1), (layout.Lines[2].Start, layout.Lines[2].Length));
        Assert.Equal(48, layout.Width);

        // Wider: the first two words on a line.
        layout = TextLayout.Create(Text, style, new TextLayoutOptions { MaxWidth = 80, LineBreakDictionary = dictionary });
        Assert.Equal(2, layout.LineCount);
        Assert.Equal((0, 5), (layout.Lines[0].Start, layout.Lines[0].Length));

        // The dictionary changes nothing to a text of another script, nor to a text that is not wrapped.
        Assert.Equal(1, TextLayout.Create("AAAAAA", style, new TextLayoutOptions { MaxWidth = 50, LineBreakDictionary = dictionary }).LineCount);
        Assert.Equal(1, TextLayout.Create(Text, style, new TextLayoutOptions { LineBreakDictionary = dictionary }).LineCount);
        Assert.Null(TextLayoutOptions.Default.LineBreakDictionary);
    }

    [Theory]
    [MemberData(nameof(IcuLineBreaks))]
    public void ThaiLaoKhmerAndBurmeseLinesBreakBetweenWordsAsIcu(string text, int[] expected)
    {
        // Each character is a box of 16 pixels, wider than the layout: a line ends at each break opportunity.
        var builder = FontSamples.Boxes();
        foreach (var character in text)
        {
            if (character != ' ')
            {
                builder.CharacterMap[character] = FontSamples.BoxA;
            }
        }

        var style = new TextStyle(FontTestSupport.Load(builder), 16);
        var layout = TextLayout.Create(text, style, new TextLayoutOptions { MaxWidth = 1, LineBreak = TextLineBreak.Strict });
        Assert.Equal(expected, layout.Lines.Skip(1).Select(line => line.Start).ToArray());
    }

    /// <summary>
    /// Texts of Thai, Lao, Khmer and Burmese, and the positions where the line break iterator of ICU 79.1 (the release
    /// of the word lists of Meziantou.Framework.Unicode.Dictionaries) breaks them, other than the end of the text, with
    /// the root locale: sentences, random sequences of the characters of each script mixed with spaces, letters, digits
    /// and punctuation, and random pieces of the sentences put together.
    /// </summary>
    public static TheoryData<string, int[]> IcuLineBreaks => new()
    {
        { "\u0E21\u0E19\u0E38\u0E29\u0E22\u0E4C\u0E17\u0E31\u0E49\u0E07\u0E2B\u0E25\u0E32\u0E22\u0E40\u0E01\u0E34\u0E14\u0E21\u0E32\u0E21\u0E35\u0E2D\u0E34\u0E2A\u0E23\u0E30\u0E41\u0E25\u0E30\u0E40\u0E2A\u0E21\u0E2D\u0E20\u0E32\u0E04\u0E01\u0E31\u0E19\u0E43\u0E19\u0E40\u0E01\u0E35\u0E22\u0E23\u0E15\u0E34\u0E28\u0E31\u0E01\u0E14\u0E34\u0E4C\u0E41\u0E25\u0E30\u0E2A\u0E34\u0E17\u0E18\u0E34 \u0E15\u0E48\u0E32\u0E07\u0E21\u0E35\u0E40\u0E2B\u0E15\u0E38\u0E1C\u0E25\u0E41\u0E25\u0E30\u0E21\u0E42\u0E19\u0E18\u0E23\u0E23\u0E21 \u0E41\u0E25\u0E30\u0E04\u0E27\u0E23\u0E1B\u0E0F\u0E34\u0E1A\u0E31\u0E15\u0E34\u0E15\u0E48\u0E2D\u0E01\u0E31\u0E19\u0E14\u0E49\u0E27\u0E22\u0E40\u0E08\u0E15\u0E19\u0E32\u0E23\u0E21\u0E13\u0E4C\u0E41\u0E2B\u0E48\u0E07\u0E20\u0E23\u0E32\u0E14\u0E23\u0E20\u0E32\u0E1E", [6, 10, 14, 18, 20, 22, 27, 30, 34, 37, 40, 42, 55, 58, 64, 68, 70, 76, 79, 87, 90, 93, 100, 103, 106, 110, 119, 123] },
        { "\u0E20\u0E32\u0E29\u0E32\u0E44\u0E17\u0E22\u0E40\u0E1B\u0E47\u0E19\u0E20\u0E32\u0E29\u0E32\u0E23\u0E32\u0E0A\u0E01\u0E32\u0E23\u0E02\u0E2D\u0E07\u0E1B\u0E23\u0E30\u0E40\u0E17\u0E28\u0E44\u0E17\u0E22", [4, 7, 11, 15, 21, 24] },
        { "\u0E2A\u0E27\u0E31\u0E2A\u0E14\u0E35\u0E04\u0E23\u0E31\u0E1A \u0E27\u0E31\u0E19\u0E19\u0E35\u0E49\u0E2D\u0E32\u0E01\u0E32\u0E28\u0E14\u0E35\u0E21\u0E32\u0E01 \u0E46 \u0E44\u0E1B\u0E40\u0E17\u0E35\u0E48\u0E22\u0E27\u0E01\u0E31\u0E19\u0E44\u0E2B\u0E21", [6, 11, 14, 17, 22, 24, 28, 30, 32, 38, 41] },
        { "\u0E01\u0E23\u0E38\u0E07\u0E40\u0E17\u0E1E\u0E21\u0E2B\u0E32\u0E19\u0E04\u0E23\u0E40\u0E1B\u0E47\u0E19\u0E40\u0E21\u0E37\u0E2D\u0E07\u0E2B\u0E25\u0E27\u0E07\u0E02\u0E2D\u0E07\u0E1B\u0E23\u0E30\u0E40\u0E17\u0E28\u0E44\u0E17\u0E22", [13, 17, 22, 26, 29] },
        { "\u0E23\u0E32\u0E04\u0E32 100 \u0E1A\u0E32\u0E17 (\u0E1B\u0E23\u0E30\u0E21\u0E32\u0E13 $3) \u0E15\u0E48\u0E2D\u0E04\u0E19", [5, 9, 13, 21, 25, 28] },
        { "\u0E1C\u0E21\u0E0A\u0E2D\u0E1A\u0E01\u0E34\u0E19\u0E02\u0E49\u0E32\u0E27\u0E1C\u0E31\u0E14\u0E01\u0E38\u0E49\u0E07\u0E01\u0E31\u0E1A\u0E15\u0E49\u0E21\u0E22\u0E33", [2, 5, 8, 12, 15, 19, 22] },
        { "\u0E2F\u0E25\u0E2F \u0E41\u0E25\u0E30\u0E2D\u0E37\u0E48\u0E19\u0E46 \u0E2D\u0E35\u0E01\u0E21\u0E32\u0E01\u0E21\u0E32\u0E22", [4, 7, 13, 16] },
        { "\u0EA1\u0EB0\u0E99\u0EB8\u0E94\u0E97\u0EB8\u0E81\u0E84\u0EBB\u0E99\u0EC0\u0E81\u0EB5\u0E94\u0EA1\u0EB2\u0EA1\u0EB5\u0EAD\u0EB4\u0E94\u0EAA\u0EB0\u0EAB\u0EBC\u0EB0 \u0EC1\u0EA5\u0EB0 \u0EAA\u0EB0\u0EC0\u0EDD\u0EB5\u0E9E\u0EB2\u0E9A\u0E81\u0EB1\u0E99\u0EC3\u0E99\u0E94\u0EC9\u0EB2\u0E99\u0E81\u0EBD\u0E94\u0E95\u0EB4\u0EAA\u0EB1\u0E81 \u0EC1\u0EA5\u0EB0 \u0EAA\u0EB4\u0E94\u0E97\u0EB4", [5, 11, 15, 17, 19, 28, 32, 40, 43, 45, 49, 58, 62] },
        { "\u0EAA\u0EB0\u0E9A\u0EB2\u0E8D\u0E94\u0EB5 \u0E9E\u0EB2\u0EAA\u0EB2\u0EA5\u0EB2\u0EA7\u0E87\u0EC8\u0EB2\u0E8D", [8, 12, 15] },
        { "\u0E9B\u0EB0\u0EC0\u0E97\u0E94\u0EA5\u0EB2\u0EA7\u0EA1\u0EB5\u0E99\u0EB0\u0E84\u0EAD\u0E99\u0EAB\u0EBC\u0EA7\u0E87\u0EA7\u0EBD\u0E87\u0E88\u0EB1\u0E99", [5, 8, 10] },
        { "\u1798\u1793\u17BB\u179F\u17D2\u179F\u1791\u17B6\u17C6\u1784\u17A2\u179F\u17CB\u1780\u17BE\u178F\u1798\u1780\u1798\u17B6\u1793\u179F\u17C1\u179A\u17B8\u1797\u17B6\u1796 \u1793\u17B7\u1784\u179F\u1798\u1797\u17B6\u1796\u1780\u17D2\u1793\u17BB\u1784\u179F\u17B7\u1791\u17D2\u1792\u17B7 \u1793\u17B7\u1784\u179F\u17C1\u1785\u1780\u17D2\u178A\u17B8\u1790\u17D2\u179B\u17C3\u1790\u17D2\u1793\u17BC\u179A", [6, 13, 18, 21, 29, 32, 37, 42, 49, 52] },
        { "\u1797\u17B6\u179F\u17B6\u1781\u17D2\u1798\u17C2\u179A\u1787\u17B6\u1797\u17B6\u179F\u17B6\u1795\u17D2\u179B\u17BC\u179C\u1780\u17B6\u179A\u1793\u17C3\u1794\u17D2\u179A\u1791\u17C1\u179F\u1780\u1798\u17D2\u1796\u17BB\u1787\u17B6", [9, 11, 23, 25, 31] },
        { "\u179F\u17BD\u179F\u17D2\u178F\u17B8 \u178F\u17BE\u17A2\u17D2\u1793\u1780\u179F\u17BB\u1781\u179F\u1794\u17D2\u1794\u17B6\u1799\u1791\u17C1?", [7, 9, 16, 22] },
        { "\u101C\u1030\u1010\u102D\u102F\u1004\u103A\u1038\u101E\u100A\u103A \u1010\u1030\u100A\u102E\u101C\u103D\u1010\u103A\u101C\u1015\u103A\u101E\u1031\u102C \u1002\u102F\u100F\u103A\u101E\u102D\u1000\u1039\u1001\u102C\u1016\u103C\u1004\u1037\u103A\u101C\u100A\u103A\u1038\u1000\u1031\u102C\u1004\u103A\u1038", [2, 8, 12, 16, 23, 27, 37, 42] },
        { "\u1019\u103C\u1014\u103A\u1019\u102C\u1014\u102D\u102F\u1004\u103A\u1004\u1036\u101E\u100A\u103A \u1021\u101B\u103E\u1031\u1037\u1010\u1031\u102C\u1004\u103A\u1021\u102C\u101B\u103E\u1010\u103D\u1004\u103A \u1010\u100A\u103A\u101B\u103E\u102D\u101E\u100A\u103A", [13, 17, 27, 29, 31, 36] },
        { "\u1019\u1004\u103A\u1039\u1002\u101C\u102C\u1015\u102B\u104B \u1014\u1031\u1000\u1031\u102C\u1004\u103A\u1038\u101C\u102C\u1038\u104B", [7, 11, 13, 19] },
        { "Thai \u0E20\u0E32\u0E29\u0E32\u0E44\u0E17\u0E22, Lao \u0E9E\u0EB2\u0EAA\u0EB2\u0EA5\u0EB2\u0EA7, Khmer \u1797\u17B6\u179F\u17B6\u1781\u17D2\u1798\u17C2\u179A and Burmese \u1019\u103C\u1014\u103A\u1019\u102C\u1018\u102C\u101E\u102C.", [5, 9, 14, 18, 22, 27, 33, 43, 47, 55] },
        { "\u0E44\u0E17\u0E22\u0EA5\u0EB2\u0EA7\u1781\u17D2\u1798\u17C2\u179A\u1019\u103C\u1014\u103A\u1019\u102C", [] },
        { "\u0E1A\u0E1F\u0E21\u0E47\u0E22\u0E13\u0E27\u0E11\u200B\u0E50\u0E2F\u0E16\u0E40\u0E4A\u0E26\u0E41\u0E42\u0E56 \u0E18\u0E4F\u0E47\u0E3F\u0E42\u0E30\u0E16\u0E09\u0E4C\u0E43", [9, 19] },
        { "\u0E03\u0E58\u0E14\u0E39\u0E3A\u0E59\u0E24\u0E02\u0E47\u0E27\u0E03\u0E1D\u0E04\u0E2B\u0E2F\u0E0F\u0E4E\u0E4C\u0E10\u0E4A\u0E16\u0E1B\u0E47\u0E44\u0E4A", [12] },
        { "\u0E03\u0E14\u0E4F\u0E29\u0E26\u0E31\u0E56\u0E59\u0E52\u0E13\u0E01\u0E40\u0E10\u0E4B\u0E15 \u0E5B\u0E53\u0E42\u0E34\u0E49\u0E59", [16, 17] },
        { "\u0E4D\u0E11\u0E5B\u0E05\u0E14\u0E30 \u0E36\u0E12\u0E31\u0E2F\u0E2E\u0E29\u0E44\u0E26\u0E5B\u0E14\u0E2C\u0E40\u0E16\u0E0E\u0E5B\u0E4C\u0E31", [3, 7, 16] },
        { "\u0E48\u0E52\u0E59\u0E1E\u0E39\u0E35\u0E56\u0E0D\u0E21", [] },
        { "\u0E0F\u0E21\u0E45\u0E42\u0E14\u0E3F\u0E2C\u0E3F\u0E03\u0E1D\u0E3A\u0E28\u0E21\u0E1F\u0E25\u0E03\u0E06\u0E57\u0E02\u0E31\u0E11\u0E0B\u0E33\u0E1D\u0E12\u0E0E\u0E19\u0E56\u0E5B\u0E2D", [3, 29] },
        { "\u0E0C\u200B\u0E29\u0E06\u0E1C\u0E03\u0E5B\u0E0E\u0E59\u0E18", [2, 7] },
        { "\u0E3F\u0E55\u0E2A\u0E20\u0E44\u0E55\u0E2F\u0E1D\u0E3A\u0E56\u0E05\u0E55\u0E1A\u0E2B\u0E43", [] },
        { "\u0E01\u0E09\u0E13\u0E43\u0E06 \u0E16", [6] },
        { "\u0E2C\u0E57\u0E22\u0E0Aa\u0E4C\u0E57\u0E54\u0E17)\u0E0A\u0E58\u0E2D\u0E04\u0E4F\u0E59", [] },
        { "\u0E22\u0E56\u0E54\u0E14\u0E15\u0E09\u0E26\u0E01\u0E2A\u0E1E\u0E2C\u0E36\u0E12\u0E31\u0E18\u0E12\u0E51\u0E01\u0E33\u0E49\u0E04\u0E1D\u0E04\u0E15\u0E42\u0E1A\u0E19", [24] },
        { "\u0E4C\u0E21\u0E5B\u0E11\u0E33\u0E32\u0E48\u0E1D\u0E11\u0E19\u0E59\u0E19\u0E22\u0E1Fa\u0E3F\u0E28\u0E02\u0E4D\u0E51\u0E2B\u0E4A\u0E54", [3] },
        { "\u1014\u103A\u1019\u102C\u1018\u102C\u0E22\u0E40\u0E1B\u0E47\u0E19\u0E20\u0E32\u0E29\u0E32\u0E23\u0E32\u0E0A\u0E01\u0E32\u0E23\u0E02\u0E2D\u0E35\u0E49\u0E2D\u0E32\u0E01\u0E32\u0E28\u0E14\u0E35\u0E21\u0E32\u0E01 \u0E46\u0E32\u0E19\u0E04\u0E23\u0E40\u0E1B\u0E47\u0E19\u0E40\u0E21\u0E37\u0E2D", [2, 4, 7, 11, 15, 18, 21, 25, 30, 32, 36, 38, 41, 45] },
        { "\u0E22\u0E4C\u0E17\u0E31\u0E49\u0E07\u0E2B\u0E25\u0E32\u0E22\u0E40\u0E01\u0E34\u0E14\u0E19\u0E20", [2, 6, 10, 14] },
        { "\u0E01 \u0E1A \u0E27\u0E31\u0E19\u0E19\u0E2B\u0E32\u0E19\u0E04\u0E23\u0E40\u0E1B\u0E47\u0E19\u0E40\u0E21\u0E37\u0E2D\u0E07\u0E2B\u0E25", [2, 4, 7, 11, 13, 17, 22] },
        { "\u1798\u17C2\u179A\u1019\u103C\u1014\u103A\u1019\u102C\u103A\u1019\u0E31\u0E14\u0E01\u0E38\u0E49\u0E07\u0E01\u0E31\u0E1A\u0E15\u0E49\u0E21\u0E22\u0E33\u0E20\u0E32\u0E29\u0E32", [5, 7, 10, 13, 17, 20, 25] },
        { "\u0E20\u0E32\u0E29\u0E32\u0E23\u0E21\u0E32\u0E22Burmese \u1019\u103C\u1014\u103A\u1019\u102C\u1018\u102C\u101E", [4, 16, 22, 24] },
        { "\u179F\u17B6\u1781\u17D2\u1798\u17C2 \u0E2D\u0E35\u0E01\u0E21\u0E32\u0E01\u0E21\u0E32\u0E22", [2, 7, 10] },
        { "100 \u0E1A\u0E32\u0EB2\u0EA7", [4] },
        { "\u0E2A\u0E23\u0E30\u0E41\u0E25\u0E30\u0E40\u0E2A\u0E19\u0E40\u0E01\u0E35\u0E22\u0E23\u0E15\u0E34\u0E28\u0E31\u0E01\u0E07\u0E01\u0E31\u0E1A\u0E15\u0E49\u0E21\u0E22\u0E33\u0E44\u0E17\u0E22", [3, 6, 9, 13, 16, 19, 23, 28] },
        { "\u0E22\u0EA5\u0EB2\u0EA7\u1781\u17D2\u1798\u17C2\u179A\u1019\u0EB2\u0EA7, Khmer \u1797\u17B6", [14, 20] },
        { "\u0E27\u0E01\u0E31\u0E19\u0E44\u0E2B\u0E21\u0E29\u0E32\u0E44\u0E17\u0E22\u0E40\u0E19\u0E44\u0E2B\u0E21", [4, 7, 9, 12, 14] },
        { "\u0E97\u0EB0\u0EDC\u0E8C\u0E95\u0E9D", [] },
        { "\u0EB6\u0E98(\u0EDE\u0EC6\u0EC9\u0EBB\u0EAC\u0E96 \u0E89\u0E89\u0EBD\u0ECC\u0EA9\u0EB9\u0ED8\u0EB0\u0EDC", [10] },
        { "\u0EB2\u0ED9\u0ED1\u0E8F\u0ED9\u0ED0\u0EAF\u0ECA\u0E95", [] },
        { "\u0EC1\u0E8F\u0EAA\u0EC6\u0EB6\u0EC9\u0E9B\u0E92 \u0E93\u0EB0\u0E82\u0E87\u0E90", [9, 11] },
        { "\u0EBA.\u0EAF\u0EBA\u0E93\u0EB3\u0EB7\u0E82\u0E81\u0ECD", [7, 8] },
        { "\u0EDC\u0EBC\u0EDC\u0E92\u0EC3\u0EDC", [] },
        { "\u0E99\u0EC6\u0ECD\u0E88\u0E91\u0EC1\u0EB3\u0EBA\u0EB8\u0EB5\u0E95\u0E84\u0E9A\u0EDD\u0ED0-\u0EAA\u0EC8\u0EA3\u0E8A\u0EDE\u0E97\u0EC8\u0EA1\u0EB8\u0E93\u0E8F", [11, 16, 23] },
        { "\u0EC4\u0EAC\u0EB3\u0E93\u0ED4\u0EAB1\u0EA1\u0E94.\u0EB6\u0ED7\u0EA8\u0E9C\u0E9E\u0EA2\u0E94\u0E8F  ", [] },
        { "\u0EC1\u0EB2\u0ECD\u0EC4\u0EB0", [] },
        { "\u0EBA\u0ED8\u0ED4\u0E8C\u0E89\u0EC2\u0E9A\u0EC2\u0E9D\u0E82\u0E90", [5, 9] },
        { "\u0EB6\u0EA8\u0EDD\u0E8A\u0EA9\u0EAD\u0EBC\u0E94", [] },
        { "\u0E87,\u0EAA\u0EC9\u0ED4\u0ED1\u0EAA\u0EA1\u0EC3\u0EB1\u0E9B\u0EBD\u0E8F\u200B\u0E93\u0E9E\u0ECB\u0E98\u0ED9\u0EB0\u0E91\u0E90\u0E97\u0EB3\u0EBC\u0EAC\u0ED5\u0ED0\u0E98", [14, 22] },
        { "\u0EA7\u1781\u17D2\u1798\u17C2\u179A\u1019\u103C\u1014\u103A\u0E29\u0E32\u0E44\u0E17\u0E22, Lao ", [12, 17] },
        { "\u17C2\u179A and Burmese\u0EB1\u0E99", [3, 7] },
        { "d Burmese \u1019\u103C\u1014\u103A\u0EB2\u0EA7\u0E87\u0EC8\u0EB2\u0E8D", [2, 10, 16] },
        { "\u0E97\u0E94\u0EA5\u0EB2\u0EA7\u0EA1\u0EB5\u0E99\u0EB0\u0E84\u0EAD\u0E99 \u0E9E\u0EB2\u0EAA\u0EB2\u0EA5\u0EB2\u0EA7\u0E87\u179F\u17B6\u1781\u17D2\u1798\u17C2\u179A and Burmese", [2, 5, 7, 13, 15, 17, 20, 23, 29, 33] },
        { "\u0EA5\u0EB2\u0EA7\u1781\u17D2\u1798\u17C2\u179A\u0EA5\u0EB2\u0EA7\u0EA1\u0EB5\u0E99\u0EB0\u0E84", [11, 13, 15] },
        { "\u0E44\u0E17\u0E22,o \u0E9E\u0EB2\u0EAA\u0EB2\u0EA5\u0EB2\u0EA7, Khmer \u0EB0\u0E84\u0EAD\u0E99\u0EAB\u0EBC\u0EA7\u0E87\u0EA7\u0EBD\u0E87\u0E88\u0EB1\u0E99\u0EBD\u0E87\u0E88\u0EB1\u0E99", [6, 10, 15, 21, 22, 25, 29, 32, 35, 37] },
        { "\u0E87\u0EA7\u0EBD\u0E87\u0E88\u0EB1\u0E99\u0E44\u0E17\u0E22\u0EA5\u0EB2\u0EA7\u1781\u17D2i \u0E20\u0E32\u0E29\u0E32\u0E44\u0E17\u0E22, L", [1, 17, 21, 26] },
        { " Khmer \u1797\u17B6\u179F\u17B6\u1781\u17D2\u1798\u17C2\u179A a\u0E17\u0E22\u0EA5\u0EB2\u0EA7\u1781\u17D2\u1798\u17C2\u179A\u1019\u103C\u1014\u103A\u1019\u0E8D", [1, 7, 17, 32] },
        { "\u0EA1\u0EB5\u0EAD\u0EB4\u0E94\u0EAA\u0EB0\u0EAB\u0EBC\u0EB0 \u0EC1\u0EA5\u0EB0 \u0EAA\u0EB0\u0EA5\u0EB2\u0EA7\u0EA1\u0EB5\u0E99\u0EB0\u0E84\u0EAD\u0E99", [2, 11, 15, 17, 20, 22] },
        { "i \u0E20\u0E32\u0E29\u0E32\u0E44\u0E20\u0E32\u0E29\u0E32\u0E44\u0E17\u0E22, L\u0E97\u0E94\u0EA5\u0EB2\u0EA7\u0EA1\u0EB5\u0E99\u0EB0\u0E84\u0EAD\u0E99", [2, 6, 11, 16, 19, 22, 24] },
        { "\u17DA\u17A6\u179F\u17CE\u178D\u179C\u17DD\u17D4\u17B8\u17F8", [1, 4, 9] },
        { "\u17B5\u17CE\u17F5\u17F8\u17CC\u1799\u17DB\u17A9\u178D\u1796\u17F8\u17C7\u1788\u17CA\u17E0\u17E0\u1798", [] },
        { ")\u17F8)\u17E8\u17E8\u17DB\u17E4", [] },
        { "\u200B\u17DC\u1784\u17C1\u17DD\u17F5\u17C7\u178F\u17F1\u17A8\u17C2\u17C5\u17BD\u17B2\u178E\u17A0\u1780\u17E5\u1797\u17DC\u17BB\u17E9\u17DD\u178F\u17E0\u17D3\u1785\u1795\u17AE\u17DB", [1, 2, 14, 15, 27, 28] },
        { "\u178C)\u17AE\u17E6\u17DA\u17E9-\u17C1\u17A4\u17E7\u17DA)(\u17C5\u1791\u17E3\u17E4\u17A2\u17DB\u17BE\u17BB\u17E9\u1791\u17F6", [5, 8, 12] },
        { "\u17E3\u17B7a\u17CD\u17B7\u17A8\u17B6 \u1798\u17AF\u1780\u17F1\u178E\u17BA\u17D4\u200B\u1787\u17C2\u1794\u179C", [8, 16] },
        { "\u17F8\u17F0\u17AC\u17CD\u17D9\u17A6\u1795\u17AD\u17AF\u17D1\u17E6\u17C3\u179B1\u17BF,\u178E\u178F\u1796\u17B4\u17BC\u17B1\u178B\u17C5 ", [6, 8, 17, 21, 22] },
        { "\u17F8\u179B\u17DB\u17B0\u178B\u17E3\u178F\u17C2\u17A0\u17C8\u17F1\u17F9\u17C6\u17D9\u17CB\u17E1\u17C2", [8] },
        { "\u17B3\u17C9\u17CF\u17A7\u1782\u17D7", [4] },
        { "\u17E8\u1790\u17AA\u17BC\u17F5\u17C5\u179E\u17DD\u17A4\u17B1\u178F\u17CD\u1798\u17C6\u17C8", [6, 9, 10, 12] },
        { "\u17D4\u179F\u17C5\u200B\u17F3 \u1783\u17F5\u17A8\u1796\u17BC\u17BA\u17E0\u17B6(\u1789\u1782\u17E8\u17A6\u17BA\u178B", [1, 4, 6, 9] },
        { "\u17CD\u17C2\u1780\u17E8(\u1797\u17E4\u1795\u179B\u1786\u17E2\u17C5\u1780\u17E7\u17BF\u17C1\u17C5\u1787\u1780\u17CE\u17BF\u1790\u17AE\u178D\u17CC\u178A\u17CA\u1788\u17E6\u17C4", [17, 18, 21, 22, 23, 27] },
        { " \u1793\u17B7\u1784\u179F\u1798\u17B6\u1797\u17B6\u179F\u17B6", [1, 4, 7] },
        { "\u17B6\u179F\u17B6\u1781\u17D2\u1798\u17C2\u179A and Bu\u1797\u17B6\u179F\u17C1?", [1, 3, 9, 13, 17] },
        { "\u0EA5\u0EB2\u0EA7\u1781\u17D2\u1798\u17C2\u179A\u1019\u103C\u1014\u103A\u1019\u17D2\u179A\u1791\u17C1\u179F\u1780\u1798\u17D2\u1796\u17BB\u1787\u17B6\u17D2\u1796\u17BB\u1787\u17B6", [12, 15, 18, 23, 28] },
        { "\u1792\u17B7 \u1793\u17B7\u1784\u179F\u17C1\u1785\u1780\u1794\u17D2\u1794\u17B6\u1799\u1791\u17C1?\u0E17\u0E22\u0EA5\u0EB2\u0EA7\u1781\u17D2\u1798\u17C2\u179A\u1019\u103C\u1014\u103A\u1019\u102C", [3, 6, 9, 10, 14, 15, 18] },
        { "\u1787\u17B6\u1796\u17BB\u1787\u17B6", [2, 4] },
        { "\u17C1\u179F\u1780\u1798\u17D2\u1796\u17BB \u1019\u103C\u1014\u103A", [1, 3, 8] },
        { "\u179F\u17BD\u179F\u17D2\u178F\u17B8 \u178F\u17BE\u17A2\u17D2\u1793\u1780hmer \u1797\u17B6\u179F\u17B6\u1781\u17D2\u1798\u17C2\u179A\u1781\u17D2\u17D2\u1794\u17B6\u1799\u1791\u17C1?", [7, 9, 18, 22, 27, 33] },
        { "\u17BB\u179F\u17D2\u179F\u1791\u17B6\u17C6\u1784\u17A2\u179F\u17CB\u1780\u17BE\u1797\u17B6\u179F\u17B6\u1781\u17D2\u1798\u17C2\u179A\u1787\u17B6\u1797\u17B6\u179F\u17B6\u1795 Khmer \u1797\u17B6\u179F\u17B6\u1781\u17D2\u1798\u17B6", [4, 11, 13, 22, 24, 28, 30, 36, 38, 40] },
        { "\u179C\u1780\u17B6\u179A\u1793\u17C3\u1794\u17D2\u179A\u1791\u17C1\u179F\u1780\u1798\u17D2\u1796\u17BB\u1787\u17B6Lao \u0E9E\u0EB2\u0EAA\u0EB2\u0EA5\u0EB2\u0EA7, Khmer ", [3, 6, 12, 23, 27, 32] },
        { "\u179F\u17BB\u1781\u179F\u1794\u17D2\u1794\u17B6\u1799\u1791\u17C1? \u0E20\u0E32\u0E29\u0E32\u0E44\u0E17\u0E22, Lao \u0E9E\u0EB2\u0EAA", [9, 13, 17, 22, 26] },
        { "\u1081\u1003\u106E\u1098(\u1079\u1074\u101D\u1047\u105C\u102E\u1072\u1065\u1019\u1097\u1047\u1005\u107F\u200B\u1031\u105D\u108B\u107D\u1077\u106D\u104A\u105B\u109D", [13, 19, 26] },
        { "\u1093\u107F\u1058\u104C\u1079\u1070\u1013\u1071\u1093\u1098\u100B,\u1085\u1049\u1018\u1058)\u107A\u200B\u1088\u107B\u1050\u109A\u106A\u103F11\u1017\u1031", [6, 19] },
        { "\u100E\u1083\u105E\u1057\u101E\u103A1\u1078.\u104A", [4] },
        { "\u104A\u1033\u104B\u1034\u1032\u104F\u1059\u100F)\u1023\u103D\u1064\u109A\u104F\u106F\u1081\u1058\u106D", [5] },
        { "\u105F\u1033\u1065\u106B\u102F\u1050\u105A", [] },
        { "\u108A\u1022\u104B\u1034\u1009\u103A\u101C\u100F\u1079\u100C\u106F\u1014\u1033\u1024\u1082\u1007", [4, 6, 7, 9, 11, 13, 15] },
        { "\u1017\u1040\u107A\u1086\u108A\u106E\u108B", [] },
        { "\u1075\u103F\u109C\u100E.\u103F\u107A\u1066\u1084", [3] },
        { "\u1068\u1039\u1092\u105F\u1073\u1014\u104A\u104C\u101D\u1031 \u1006", [7, 11] },
        { "\u1068\u1062\u107E\u1028\u1052\u1038\u101C\u106A\u107C", [6] },
        { "\u1027\u1000\u103B\u1062\u1094\u1086\u102E\u1047\u1028\u1045\u1012\u108B\u1059\u1099\u106D\u1067", [1] },
        { "\u1042\u1046\u108A\u1061-\u100D\u1040\u10081\u100C\u100D\u101C\u109C\u1089\u1043\u1097\u105A\u109A\u102A\u101B\u106E\u1020\u104E\u103B\u1031\u1065", [5, 10, 11, 18, 19, 21] },
        { " \u1014\u1031\u1000\u1031\u102C\u1004\u1015\u102B\u104B \u1014\u1031\u1000\u1031\u102C\u1004\u103A\u1038\u101C\u102C\u1038\u104B", [1, 3, 6, 7, 11, 13, 19] },
        { "\u0E20\u0E32\u0E29\u0E32\u0E44\u0E17\u0E22, Lao \u0E9E\u0EB2\u0EAA\u0EB2\u0EA5\u0EB2\u0EA7\u0E44\u0E17\u0E22\u0EA5\u0EB2\u0EA7\u1781", [4, 9, 13, 17] },
        { "\u0E20\u0E32\u0E29\u0E32\u0E44\u0E17\u0E22, and Burmese \u1019\u103C\u1014\u102C\u101B\u103E\u1010\u103D\u1004\u103A \u1010\u0EA5\u0EB2\u0EA7\u1781\u17D2\u1798\u17C2\u179A\u1019", [4, 9, 13, 21, 23, 25, 27, 32] },
        { "\u1015\u102B\u104B \u103A\u1019", [4] },
        { "\u100A\u103A\u101B\u103E\u102D\u101E\u100A\u103A\u1014\u102D\u102F\u1004\u103A\u1004\u1036\u101E\u100A\u103A \u1021\u101B\u103E\u1031\u1037\u1010\u1031\u102C\u1004\u103A\u1004\u1036\u17B6\u1781\u17D2\u1798\u17C2\u179A ", [2, 5, 8, 15, 19, 29, 32] },
        { "\u103C\u1014\u103A\u1797\u17B6\u179F\u17B6\u1781\u17D2\u1798\u17C2\u179A an\u1019\u103C\u1014\u103A\u1019\u102C", [13] },
        { "\u103C\u1014\u103A\u1019\u102C\u1781\u17D2\u1798\u17C2\u179A\u1019\u103C\u1014\u103A\u1019\u102C\u0EB2\u0EA7, K", [1, 3, 20] },
        { "\u0EB2\u0EA7\u1781\u17D2\u1798\u17C2\u179A\u1019\u103C\u103C\u1014\u103A\u1019\u102C\u1014\u102D\u102F\u1004\u103A\u1004\u1036\u101E\u100A\u103A \u1021\u101B\u0E44\u0E17\u0E22\u0EA5\u0EB2\u0EA7\u1781\u17D2\u1798\u17C2\u179A\u1019\u103C\u1014\u103A\u1019\u102C\u0EB2\u0EA7\u1781\u17D2\u1798\u17C2", [10, 12, 14, 21, 25] },
        { "Lao \u0E9E\u103A\u1038\u101C\u102C\u1038\u104B", [4, 7] },
        { "\u1019\u102C,  Khme", [5] },
    };

    [Fact]
    public void LinesAreAlignedInTheWidthOfTheLayout()
    {
        // Two lines of 32 and 8 pixels, in 40 pixels.
        static TextLayout Create(TextAlignment alignment, double maxWidth = 40)
            => TextLayout.Create("AA\nB", Style, new TextLayoutOptions { MaxWidth = maxWidth, Alignment = alignment });

        var layout = Create(TextAlignment.Start);
        Assert.Equal((0, 0), (layout.Lines[0].X, layout.Lines[1].X));
        layout = Create(TextAlignment.Center);
        Assert.Equal((4, 16), (layout.Lines[0].X, layout.Lines[1].X));
        AssertRectangles(layout, new PointD(0, 0), A(4, 0), A(20, 0), B(16, 16));
        layout = Create(TextAlignment.End);
        Assert.Equal((8, 32), (layout.Lines[0].X, layout.Lines[1].X));
        AssertRectangles(layout, new PointD(0, 0), A(8, 0), A(24, 0), B(32, 16));

        // Without a width, lines are aligned in the width of the widest one.
        layout = Create(TextAlignment.Center, double.PositiveInfinity);
        Assert.Equal((0, 12), (layout.Lines[0].X, layout.Lines[1].X));
        layout = Create(TextAlignment.End, double.PositiveInfinity);
        Assert.Equal((0, 24), (layout.Lines[0].X, layout.Lines[1].X));
        Assert.Equal(32, layout.Width);
    }

    [Fact]
    public void JustifiedLinesAreStretchedByTheirSpaces()
    {
        // "A A A A" in 60 pixels: "A A A" is 64, so the first line is "A A", 40 pixels, and its space gets the 20 that
        // are left. The last line of a paragraph is not stretched.
        var layout = TextLayout.Create("A A A A", Style, new TextLayoutOptions { MaxWidth = 60, Alignment = TextAlignment.Justify });
        Assert.Equal(2, layout.LineCount);
        Assert.Equal(new TextLine(0, 4, 0, 0, 60, 16, 13, false), layout.Lines[0]);
        Assert.Equal(new TextLine(4, 3, 0, 16, 40, 16, 13, false), layout.Lines[1]);
        AssertRectangles(layout, new PointD(0, 0), A(0, 0), A(44, 0), A(0, 16), A(24, 16));

        // Three words: each of the two spaces gets half. A line without space is not stretched.
        layout = TextLayout.Create("B B B A", Style, new TextLayoutOptions { MaxWidth = 50, Alignment = TextAlignment.Justify });
        Assert.Equal(new TextLine(0, 6, 0, 0, 50, 16, 13, false), layout.Lines[0]);
        AssertRectangles(layout, new PointD(0, 0), B(0, 0), B(21, 0), B(42, 0), A(0, 16));
        layout = TextLayout.Create("AA AA", Style, new TextLayoutOptions { MaxWidth = 40, Alignment = TextAlignment.Justify });
        Assert.Equal(32, layout.Lines[0].Width);
    }

    [Fact]
    public void JustifiedChineseAndJapaneseTextIsStretchedBetweenItsCharacters()
    {
        // The ideographs one, three and two are drawn as A, C and B (16, 12 and 8 pixels). The first line is the three
        // first ideographs, 36 pixels: it has no space, so by default it is not stretched.
        var style = new TextStyle(Ideographs, 16);
        var layout = TextLayout.Create("\u4E00\u4E09\u4E8C\u4E09", style, new TextLayoutOptions { MaxWidth = 40, Alignment = TextAlignment.Justify });
        Assert.Equal(36, layout.Lines[0].Width);
        Assert.Equal(TextJustification.InterWord, TextLayoutOptions.Default.Justification);

        // Between the characters, the 4 pixels that are left are shared by the two places between the characters. The
        // last line of the paragraph is not stretched.
        var options = new TextLayoutOptions { MaxWidth = 40, Alignment = TextAlignment.Justify, Justification = TextJustification.Auto };
        layout = TextLayout.Create("\u4E00\u4E09\u4E8C\u4E09", style, options);
        Assert.Equal(new TextLine(0, 3, 0, 0, 40, 16, 13, false), layout.Lines[0]);
        Assert.Equal(new TextLine(3, 1, 0, 16, 12, 16, 13, false), layout.Lines[1]);
        AssertRectangles(layout, new PointD(0, 0), A(0, 0), C(18, 0), B(32, 0), C(0, 16));

        // The positions of the text follow the glyphs: the room after a character belongs to it.
        Assert.Equal(new RectangleD(18, 0, 0, 16), layout.GetCaretRectangle(1));
        Assert.Equal(new RectangleD(32, 0, 0, 16), layout.GetCaretRectangle(2));
        Assert.Equal(0, layout.HitTest(new PointD(17, 8)).TextIndex);
        Assert.Equal(1, layout.HitTest(new PointD(19, 8)).TextIndex);
        Assert.Equal([new RectangleD(18, 0, 14, 16)], layout.GetSelectionRectangles(1, 1));

        // In a vertical line, the room is added down the line: upright ideographs advance by 16 pixels.
        layout = TextLayout.Create("\u4E00\u4E09\u4E8C\u4E09", style, new TextLayoutOptions { WritingMode = TextWritingMode.VerticalRightToLeft, MaxHeight = 40, Alignment = TextAlignment.Justify, Justification = TextJustification.Auto });
        Assert.Equal(40, layout.Lines[0].Height);
        Assert.Equal(24, layout.GetCaretRectangle(1).Y);
        Assert.Equal(2, layout.Lines[1].Start);
    }

    [Fact]
    public void AnIdeographicSpaceIsStretchedWhenTheCharactersAre()
    {
        var style = new TextStyle(CreateIdeographs(builder => builder.CharacterMap[0x3000] = FontSamples.SpaceGlyph), 16);

        // The ideographic space is 8 pixels; the first line is 40 pixels in 44. By default it is not widened.
        var layout = TextLayout.Create("\u4E00\u3000\u4E00\u4E09", style, new TextLayoutOptions { MaxWidth = 44, Alignment = TextAlignment.Justify });
        Assert.Equal(40, layout.Lines[0].Width);

        // It is the only place the line can be stretched at: there is no room between a character and a space.
        layout = TextLayout.Create("\u4E00\u3000\u4E00\u4E09", style, new TextLayoutOptions { MaxWidth = 44, Alignment = TextAlignment.Justify, Justification = TextJustification.Auto });
        Assert.Equal(new TextLine(0, 3, 0, 0, 44, 16, 13, false), layout.Lines[0]);
        AssertRectangles(layout, new PointD(0, 0), A(0, 0), A(28, 0), C(0, 16));

        // At the end of a wrapped line, it hangs, and is not widened.
        layout = TextLayout.Create("\u4E00\u4E00\u3000\u4E09", style, new TextLayoutOptions { MaxWidth = 40, Alignment = TextAlignment.Justify, Justification = TextJustification.Auto });
        Assert.Equal(new TextLine(0, 3, 0, 0, 40, 16, 13, false), layout.Lines[0]);
        AssertRectangles(layout, new PointD(0, 0), A(0, 0), A(24, 0), C(0, 16));
    }

    [Fact]
    public void JustifiedThaiTextIsStretchedBetweenItsClusters()
    {
        // The consonants ko kai, kho khai and kho khwai are drawn as A, C and B; the vowel sara i is the mark of the
        // boxes font, drawn above and before where the pen is (4 pixels from 10 to 6 pixels before it).
        var style = new TextStyle(CreateIdeographs(builder =>
        {
            builder.CharacterMap[0x0E01] = FontSamples.BoxA;
            builder.CharacterMap[0x0E02] = FontSamples.BoxC;
            builder.CharacterMap[0x0E04] = FontSamples.BoxB;
            builder.CharacterMap[0x0E34] = FontSamples.AcuteMark;
        }), 16);
        const string Text = "\u0E01\u0E34\u0E02\u0E04 \u0E01\u0E02";

        // The first word is 36 pixels, and the space after it hangs: by default the line is not stretched.
        var layout = TextLayout.Create(Text, style, new TextLayoutOptions { MaxWidth = 50, Alignment = TextAlignment.Justify });
        Assert.Equal(36, layout.Lines[0].Width);

        // The 14 pixels that are left go between the clusters, 7 each: the mark stays above its consonant.
        layout = TextLayout.Create(Text, style, new TextLayoutOptions { MaxWidth = 50, Alignment = TextAlignment.Justify, Justification = TextJustification.Auto });
        Assert.Equal(new TextLine(0, 5, 0, 0, 50, 16, 13, false), layout.Lines[0]);
        AssertRectangles(layout, new PointD(0, 4), A(0, 0), (new RectangleD(6, -2, 4, 2), null), C(23, 0), B(42, 0), A(0, 16), C(16, 16));
        Assert.Equal(23, layout.GetCaretRectangle(2).X);
    }

    [Fact]
    public void InterCharacterJustificationStretchesEveryScriptButTheCursiveOnes()
    {
        // "ACA" is 44 pixels in 50; its two places between characters get 3 pixels each. Latin text is not stretched
        // between its characters otherwise.
        var options = new TextLayoutOptions { MaxWidth = 50, Alignment = TextAlignment.Justify, Justification = TextJustification.InterCharacter };
        var layout = TextLayout.Create("ACA A", Style, options);
        Assert.Equal(50, layout.Lines[0].Width);
        AssertRectangles(layout, new PointD(0, 0), A(0, 0), C(19, 0), A(34, 0), A(0, 16));
        Assert.Equal(44, TextLayout.Create("ACA A", Style, new TextLayoutOptions { MaxWidth = 50, Alignment = TextAlignment.Justify, Justification = TextJustification.Auto }).Lines[0].Width);

        // In a line between words, a space gets the room before it and its own: "A A" is 40 pixels in 46, and its
        // two places are before and after the space.
        layout = TextLayout.Create("A A AA", Style, new TextLayoutOptions { MaxWidth = 46, Alignment = TextAlignment.Justify, Justification = TextJustification.InterCharacter });
        AssertRectangles(layout, new PointD(0, 0), A(0, 0), A(30, 0), A(0, 16), A(16, 16));

        // Right-to-left text: the Hebrew letters alef and bet are drawn as C and A. The first line is "alef bet alef",
        // 40 pixels in 50, with the space that hangs on its left; the last line is on the right.
        layout = TextLayout.Create("\u05D0\u05D1\u05D0 \u05D0", new TextStyle(Extended, 16), options);
        Assert.True(layout.Lines[0].IsRightToLeft);
        Assert.Equal(50, layout.Lines[0].Width);
        AssertRectangles(layout, new PointD(0, 0), C(0, 0), A(17, 0), C(38, 0), C(38, 16));

        // The letters of a cursive script join: Arabic is not stretched between its letters.
        var arabic = new TextStyle(CreateIdeographs(builder => builder.CharacterMap[0x0628] = FontSamples.BoxA), 16);
        Assert.Equal(48, TextLayout.Create("\u0628\u0628\u0628 \u0628", arabic, options).Lines[0].Width);
    }

    [Fact]
    public void TabulationStopsAlignTheTextAfterTheTabulation()
    {
        // A is 16 pixels, B 8, C 12. The text after the tabulation starts, ends, is centered at the stop, or has its
        // decimal separator there.
        static TextLayoutOptions Stops(params TextTabStop[] stops) => new() { TabStops = stops };
        var layout = TextLayout.Create("A\tB", Style, Stops(new TextTabStop(40)));
        Assert.Equal(48, layout.Width);
        AssertRectangles(layout, new PointD(0, 0), A(0, 0), B(40, 0));
        layout = TextLayout.Create("A\tBB", Style, Stops(new TextTabStop(40, TextTabAlignment.End)));
        Assert.Equal(40, layout.Width);
        AssertRectangles(layout, new PointD(0, 0), A(0, 0), B(24, 0), B(32, 0));
        AssertRectangles(TextLayout.Create("A\tBB", Style, Stops(new TextTabStop(40, TextTabAlignment.Center))), new PointD(0, 0), A(0, 0), B(32, 0), B(40, 0));
        AssertRectangles(TextLayout.Create("A\tBCB", Style, Stops(new TextTabStop(40, TextTabAlignment.DecimalSeparator, 'C'))), new PointD(0, 0), A(0, 0), B(32, 0), C(40, 0), B(52, 0));
        AssertRectangles(TextLayout.Create("A\tB.BB", new TextStyle(Extended, 16), Stops(new TextTabStop(40, TextTabAlignment.DecimalSeparator))), new PointD(0, 0), A(0, 0), B(32, 0), Hyphen(40, 0), B(48, 0), B(56, 0));

        // Without a separator, the text ends at a decimal stop.
        AssertRectangles(TextLayout.Create("A\tBB", Style, Stops(new TextTabStop(40, TextTabAlignment.DecimalSeparator))), new PointD(0, 0), A(0, 0), B(24, 0), B(32, 0));

        // Each tabulation goes to the first stop after the text before it; the text an aligned stop places ends at the
        // next tabulation.
        AssertRectangles(TextLayout.Create("A\tB\tBB", Style, Stops(new TextTabStop(24), new TextTabStop(64, TextTabAlignment.End))), new PointD(0, 0), A(0, 0), B(24, 0), B(48, 0), B(56, 0));
        AssertRectangles(TextLayout.Create("A\tBB\tB", Style, Stops(new TextTabStop(40, TextTabAlignment.End), new TextTabStop(48))), new PointD(0, 0), A(0, 0), B(24, 0), B(32, 0), B(48, 0));

        // After the last stop, the stops are every TabSize spaces: 16 pixels.
        AssertRectangles(TextLayout.Create("AA\tB", Style, new TextLayoutOptions { TabStops = [new TextTabStop(20)], TabSize = 2 }), new PointD(0, 0), A(0, 0), A(16, 0), B(48, 0));

        // A text too wide for its alignment starts where the tabulation is.
        AssertRectangles(TextLayout.Create("A\tCC", Style, Stops(new TextTabStop(30, TextTabAlignment.End))), new PointD(0, 0), A(0, 0), C(16, 0), C(28, 0));

        // The positions of the text follow the glyphs.
        layout = TextLayout.Create("A\tBB", Style, Stops(new TextTabStop(40, TextTabAlignment.End)));
        Assert.Equal(new RectangleD(24, 0, 0, 16), layout.GetCaretRectangle(2));
        Assert.Equal(2, layout.HitTest(new PointD(26, 8)).TextIndex);
        Assert.Equal(1, layout.HitTest(new PointD(20, 8)).TextIndex);

        // A fitted text has its stops scaled with it.
        var fitted = TextLayout.CreateToFit("A\tBB", Style, 20, 16, Stops(new TextTabStop(40, TextTabAlignment.End)));
        Assert.True(fitted.Width is > 19 and <= 20, $"{fitted.Width}");
    }

    [Fact]
    public void ALineIsMeasuredWithItsTabulationStops()
    {
        // "A\tBB" ends at the stop, 40 pixels; " BB" would make the text after the tabulation 32 pixels wide, so 48 in
        // all: the line ends after the space.
        var options = new TextLayoutOptions { MaxWidth = 45, TabStops = [new TextTabStop(40, TextTabAlignment.End)] };
        var layout = TextLayout.Create("A\tBB BB", Style, options);
        Assert.Equal(
            new[] { new TextLine(0, 5, 0, 0, 40, 16, 13, false), new TextLine(5, 2, 0, 16, 16, 16, 13, false) },
            layout.Lines);
        AssertRectangles(layout, new PointD(0, 0), A(0, 0), B(24, 0), B(32, 0), B(0, 16), B(8, 16));

        // In a right-to-left paragraph, the stops are measured from the right. The Hebrew letters alef, bet and gimel
        // are drawn as C, A and B: alef is on the right, and the text after the tabulation on its left.
        var hebrew = new TextStyle(Extended, 16);
        AssertRectangles(TextLayout.Create("\u05D0\t\u05D1", hebrew, new TextLayoutOptions { TabStops = [new TextTabStop(40)] }), new PointD(0, 0), A(0, 0), C(44, 0));
        AssertRectangles(TextLayout.Create("\u05D0\t\u05D2\u05D2", hebrew, new TextLayoutOptions { TabStops = [new TextTabStop(40, TextTabAlignment.End)] }), new PointD(0, 0), B(0, 0), B(8, 0), C(28, 0));

        // A vertical line on its side is the horizontal line turned.
        var horizontal = TextLayout.Create("A\tBB", Style, new TextLayoutOptions { TabStops = [new TextTabStop(40, TextTabAlignment.Center)] });
        var vertical = TextLayout.Create("A\tBB", Style, new TextLayoutOptions { WritingMode = TextWritingMode.VerticalRightToLeft, Orientation = TextOrientation.Sideways, TabStops = [new TextTabStop(40, TextTabAlignment.Center)] });
        Assert.Equal(horizontal.Width, vertical.Height);
        for (var index = 0; index <= 4; index++)
        {
            var caret = horizontal.GetCaretRectangle(index);
            Assert.Equal(new RectangleD(horizontal.Height - caret.Bottom, caret.X, caret.Height, 0), vertical.GetCaretRectangle(index));
        }
    }

    [Fact]
    public void TabulationStopsAreValidated()
    {
        Assert.Empty(TextLayoutOptions.Default.TabStops);
        Assert.Throws<ArgumentNullException>("value", () => new TextLayoutOptions { TabStops = null! });
        Assert.Throws<ArgumentException>("value", () => new TextLayoutOptions { TabStops = [new TextTabStop(20), new TextTabStop(20)] });
        Assert.Throws<ArgumentException>("value", () => new TextLayoutOptions { TabStops = [new TextTabStop(20), new TextTabStop(10)] });
        Assert.Throws<ArgumentException>("value", () => new TextLayoutOptions { TabStops = [default] });
        Assert.Throws<ArgumentException>("value", () => new TextLayoutOptions { TabStops = [.. Enumerable.Range(1, 257).Select(position => new TextTabStop(position))] });
        Assert.HasCount(256, new TextLayoutOptions { TabStops = [.. Enumerable.Range(1, 256).Select(position => new TextTabStop(position))] }.TabStops);
        Assert.Throws<ArgumentOutOfRangeException>("position", () => new TextTabStop(0));
        Assert.Throws<ArgumentOutOfRangeException>("position", () => new TextTabStop(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>("position", () => new TextTabStop(1048577));
        Assert.Throws<ArgumentOutOfRangeException>("alignment", () => new TextTabStop(10, (TextTabAlignment)4));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TextLayoutOptions { Justification = (TextJustification)3 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new TextLayoutOptions { LineBreakStrategy = (TextLineBreakStrategy)2 });

        // The stops given are copied.
        var stops = new[] { new TextTabStop(10) };
        var options = new TextLayoutOptions { TabStops = stops };
        stops[0] = new TextTabStop(20);
        Assert.Equal(10, options.TabStops[0].Position);

        var stop = new TextTabStop(12.5, TextTabAlignment.DecimalSeparator, ',');
        Assert.Equal((12.5, TextTabAlignment.DecimalSeparator, ','), (stop.Position, stop.Alignment, stop.DecimalSeparator));
        Assert.Equal(new TextTabStop(12.5, TextTabAlignment.DecimalSeparator, ','), stop);
        Assert.NotEqual(new TextTabStop(12.5, TextTabAlignment.DecimalSeparator), stop);
        Assert.True(stop == new TextTabStop(12.5, TextTabAlignment.DecimalSeparator, ','));
        Assert.True(stop != new TextTabStop(12.5));
        Assert.Equal(new TextTabStop(12.5, TextTabAlignment.DecimalSeparator, ',').GetHashCode(), stop.GetHashCode());
        Assert.Equal("12.5 DecimalSeparator", stop.ToString());
        Assert.Equal((0, TextTabAlignment.Start, '\0'), (default(TextTabStop).Position, default(TextTabStop).Alignment, default(TextTabStop).DecimalSeparator));
    }

    [Fact]
    public void OptimalLineBreakingFillsTheLinesOfAParagraphEvenly()
    {
        // B is 8 pixels, and so is a space. Greedy breaking fills the first line ("BBB BB", 48 pixels) and leaves a
        // short second line ("BB", 16 pixels, 32 left); optimal breaking leaves 24 and 8 pixels: 24 * 24 + 8 * 8 < 32 * 32.
        const string Text = "BBB BB BB BBBBB";
        Assert.Equal(TextLineBreakStrategy.Greedy, TextLayoutOptions.Default.LineBreakStrategy);
        var greedy = TextLayout.Create(Text, Style, new TextLayoutOptions { MaxWidth = 48 });
        Assert.Equal([(0, 7, 48.0), (7, 3, 16.0), (10, 5, 40.0)], greedy.Lines.Select(line => (line.Start, line.Length, line.Width)));
        var optimal = TextLayout.Create(Text, Style, new TextLayoutOptions { MaxWidth = 48, LineBreakStrategy = TextLineBreakStrategy.Optimal });
        Assert.Equal([(0, 4, 24.0), (4, 6, 40.0), (10, 5, 40.0)], optimal.Lines.Select(line => (line.Start, line.Length, line.Width)));

        // The same for justified lines: each line but the last one is stretched by its spaces.
        var justified = TextLayout.Create(Text, Style, new TextLayoutOptions { MaxWidth = 48, LineBreakStrategy = TextLineBreakStrategy.Optimal, Alignment = TextAlignment.Justify });
        Assert.Equal([(0, 4, 24.0), (4, 6, 48.0), (10, 5, 40.0)], justified.Lines.Select(line => (line.Start, line.Length, line.Width)));

        // Each paragraph is broken on its own; the first line has its indent.
        var paragraphs = TextLayout.Create(Text + "\n" + Text, Style, new TextLayoutOptions { MaxWidth = 48, LineBreakStrategy = TextLineBreakStrategy.Optimal });
        Assert.Equal([0, 4, 10, 16, 20, 26], paragraphs.Lines.Select(line => line.Start));
        var indented = TextLayout.Create(Text, Style, new TextLayoutOptions { MaxWidth = 56, FirstLineIndent = 8, LineBreakStrategy = TextLineBreakStrategy.Optimal });
        Assert.Equal([0, 4, 10], indented.Lines.Select(line => line.Start));
        Assert.Equal(8, indented.Lines[0].X);

        // In a vertical line, and in a right-to-left paragraph, the breaks are the same.
        var vertical = TextLayout.Create(Text, Style, new TextLayoutOptions { WritingMode = TextWritingMode.VerticalRightToLeft, Orientation = TextOrientation.Sideways, MaxHeight = 48, LineBreakStrategy = TextLineBreakStrategy.Optimal });
        Assert.Equal([0, 4, 10], vertical.Lines.Select(line => line.Start));
        var rightToLeft = TextLayout.Create(Text, Style, new TextLayoutOptions { Direction = TextDirection.RightToLeft, MaxWidth = 48, LineBreakStrategy = TextLineBreakStrategy.Optimal });
        Assert.Equal([0, 4, 10], rightToLeft.Lines.Select(line => line.Start));

        // Lines are not wrapped without a width, nor with NoWrap.
        Assert.Equal(1, TextLayout.Create(Text, Style, new TextLayoutOptions { LineBreakStrategy = TextLineBreakStrategy.Optimal }).LineCount);
        Assert.Equal(1, TextLayout.Create(Text, Style, new TextLayoutOptions { MaxWidth = 48, Wrapping = TextWrapping.NoWrap, LineBreakStrategy = TextLineBreakStrategy.Optimal }).LineCount);
    }

    [Fact]
    public void OptimalLineBreakingHyphenatesAndCutsWordsAsGreedyBreakingDoes()
    {
        // A word wider than the line overflows, or is cut where the options allow it.
        foreach (var create in (Func<TextLineBreakStrategy, TextLayoutOptions>[])
            [
                strategy => new() { MaxWidth = 40, LineBreakStrategy = strategy },
                strategy => new() { MaxWidth = 40, OverflowWrap = TextOverflowWrap.Anywhere, LineBreakStrategy = strategy },
                strategy => new() { MaxWidth = 40, Trimming = TextTrimming.Character, MaxLines = 2, LineBreakStrategy = strategy },
            ])
        {
            var greedy = TextLayout.Create("AAAAA B AAAAA", Style, create(TextLineBreakStrategy.Greedy));
            var optimal = TextLayout.Create("AAAAA B AAAAA", Style, create(TextLineBreakStrategy.Optimal));
            Assert.Equal(greedy.Lines, optimal.Lines);
            Assert.Equal(greedy.IsTruncated, optimal.IsTruncated);
        }

        // A soft hyphen is a place to break, where the line ends with a hyphen.
        var layout = TextLayout.Create("BB BB\u00ADBB BB", Style, new TextLayoutOptions { MaxWidth = 48, LineBreakStrategy = TextLineBreakStrategy.Optimal });
        Assert.Equal([(0, 6, 48.0), (6, 5, 40.0)], layout.Lines.Select(line => (line.Start, line.Length, line.Width)));
        Assert.Equal(1, TextLayout.Create("BB BB\u00ADBB BB", Style, new TextLayoutOptions { MaxWidth = 48, Hyphenation = TextHyphenation.None, LineBreakStrategy = TextLineBreakStrategy.Optimal }).Lines[0].Length - 2);

        // And so is each hyphenation point of the patterns of the style, when words are hyphenated.
        var style = new TextStyle(Boxes, 16) { Hyphenator = Hyphenator.Parse("a1a", options: new HyphenatorOptions { LeftHyphenMin = 1, RightHyphenMin = 1 }) };
        layout = TextLayout.Create("B AAAA", style, new TextLayoutOptions { MaxWidth = 60, Hyphenation = TextHyphenation.Automatic, LineBreakStrategy = TextLineBreakStrategy.Optimal });
        Assert.Equal(new TextLine(0, 4, 0, 0, 56, 16, 13, false), layout.Lines[0]);
        Assert.Equal(new TextLine(4, 2, 0, 16, 32, 16, 13, false), layout.Lines[1]);
        AssertRectangles(layout, new PointD(0, 0), B(0, 0), A(16, 0), A(32, 0), Hyphen(48, 0), A(0, 16), A(16, 16));
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void OptimalLineBreakingNeverLeavesMoreRoomThanGreedyBreaking()
    {
        // Random paragraphs of words of one to three letters (A, B and C are 16, 8 and 12 pixels, at most 48 pixels a
        // word) in widths of 50 to 150 pixels: every line fits, the lines cover the text, and the sum of the squares of
        // the room left at the end of the lines but the last one is never more than with greedy breaking.
        var random = new Random(3771);
        for (var iteration = 0; iteration < 300; iteration++)
        {
            var builder = new StringBuilder();
            var wordCount = random.Next(1, 40);
            for (var word = 0; word < wordCount; word++)
            {
                if (word > 0)
                {
                    builder.Append(random.Next(10) == 0 ? "  " : " ");
                }

                var letters = random.Next(1, 4);
                for (var letter = 0; letter < letters; letter++)
                {
                    builder.Append("ABC"[random.Next(3)]);
                }
            }

            var text = builder.ToString();
            var width = random.Next(50, 151);
            var alignment = random.Next(2) == 0 ? TextAlignment.Start : TextAlignment.Justify;
            var greedy = TextLayout.Create(text, Style, new TextLayoutOptions { MaxWidth = width, Alignment = alignment });
            var optimal = TextLayout.Create(text, Style, new TextLayoutOptions { MaxWidth = width, Alignment = alignment, LineBreakStrategy = TextLineBreakStrategy.Optimal });
            var position = 0;
            foreach (var line in optimal.Lines)
            {
                Assert.Equal(position, line.Start);
                Assert.True(line.Width <= width, $"{text} in {width}: a line is {line.Width} pixels");
                position += line.Length;
            }

            Assert.Equal(text.Length, position);
            if (alignment == TextAlignment.Start)
            {
                Assert.True(GetRoom(optimal) <= GetRoom(greedy) + 1e-9, $"{text} in {width}");
            }

            for (var index = 0; index <= text.Length; index++)
            {
                Assert.True(double.IsFinite(optimal.GetCaretRectangle(index).X));
            }

            double GetRoom(TextLayout layout)
            {
                var room = 0.0;
                for (var i = 0; i < layout.LineCount - 1; i++)
                {
                    room += (width - layout.Lines[i].Width) * (width - layout.Lines[i].Width);
                }

                return room;
            }
        }
    }

    [Fact]
    public void ALineCutBeforeAControlCharacterAfterAJoinerKeepsNoGlyphOfIt()
    {
        // The control character has a glyph because of the joiner before it: the line that starts at it, shaped alone, has
        // none, and no place of the text to click on (fuzz regression).
        const char Joiner = (char)0x200D;
        const char Bell = (char)0x07;
        const char VowelSign = (char)0x0D3E;
        var text = $"@{VowelSign}{VowelSign}{Joiner}{Bell}";
        var font = Font.Load(FontType1Writer.Sample().WritePfb());
        TextSpan[] spans = [new TextSpan(0, text.Length, new TextStyle(font, 16))];
        for (var width = 8; width < 80; width++)
        {
            foreach (var strategy in (TextLineBreakStrategy[])[TextLineBreakStrategy.Greedy, TextLineBreakStrategy.Optimal])
            {
                var options = new TextLayoutOptions { MaxWidth = width, OverflowWrap = TextOverflowWrap.Anywhere, LineBreakStrategy = strategy };
                var kept = TextLayoutEngine.Create(text, spans, options, 1, options.MaxWidth, options.MaxHeight);
                var shaped = TextLayoutEngine.Create(text, spans, options, 1, options.MaxWidth, options.MaxHeight, reusesShapedGlyphs: false);
                Assert.Equal(shaped.Lines, kept.Lines);
                Assert.Equal(shaped.Glyphs, kept.Glyphs);
                Assert.Equal(shaped.HitBoxes, kept.HitBoxes);
            }
        }
    }

    [Fact]
    public void OptimalLineBreakingDoesNotLeaveAMarkThatMeasuresNothingAloneOnTheLastLine()
    {
        // The paragraph shapes the Batak panongonan with the ideograph before it, which fills the line exactly: a break
        // between them adds a line and costs the same (fuzz regression).
        var style = new TextStyle(Font.Load(FontType1Writer.Sample().WritePfb()), 16);
        var options = new TextLayoutOptions { MaxWidth = 4, LineBreakStrategy = TextLineBreakStrategy.Optimal };
        var layout = TextLayout.Create("\uDC80二᯳", style, options);

        Assert.Equal([(0, 1), (1, 2)], layout.Lines.Select(line => (line.Start, line.Length)));
    }

    [Fact]
    public void OptimalLineBreakingEndsALineAfterAViramaThatMeasuresAsTheBreakBeforeIt()
    {
        // A line can end before or after a Balinese virama after a symbol; the paragraph shapes the virama with the symbol,
        // so both breaks measure the same, and the line that ends before it is narrower once it is shaped alone. Optimal
        // breaking ends the line after it, as greedy breaking does (fuzz regression).
        var style = new TextStyle(Font.Load(FontType1Writer.Sample().WritePfb()), 16);
        foreach (var text in (string[])["AAAA /᭄A A", "AO /᭄A AO", "A A A /᭄X Y"])
        {
            for (var width = 20; width < 160; width++)
            {
                var greedy = TextLayout.Create(text, style, new TextLayoutOptions { MaxWidth = width });
                var optimal = TextLayout.Create(text, style, new TextLayoutOptions { MaxWidth = width, LineBreakStrategy = TextLineBreakStrategy.Optimal });
                if (greedy.Lines.Any(line => line.Width > width))
                    continue;

                Assert.True(GetRoom(optimal) <= GetRoom(greedy) + 1e-9, $"{text} in {width}");

                double GetRoom(TextLayout layout)
                {
                    var room = 0.0;
                    for (var i = 0; i < layout.LineCount - 1; i++)
                    {
                        room += (width - layout.Lines[i].Width) * (width - layout.Lines[i].Width);
                    }

                    return room;
                }
            }
        }
    }

    [Theory]
    [InlineData(TextLineBreakStrategy.Greedy)]
    [InlineData(TextLineBreakStrategy.Optimal)]
    public void AControlCharacterAfterAZeroWidthJoinerEndsTheEmojiSequence(TextLineBreakStrategy strategy)
    {
        // The emoji are drawn with the missing glyph, 8 pixels, and the joiner and the control character take no room. The
        // control character ends the sequence: a line can end before the second emoji, which is not measured with the
        // first one.
        const string Text = "AA\U0001F600‍\0\U0001F600";
        var layout = TextLayout.Create(Text, Style, new TextLayoutOptions { MaxWidth = 40, LineBreakStrategy = strategy });

        Assert.Equal(2, layout.LineCount);
        Assert.Equal(6, layout.Lines[0].Length);
        Assert.Equal(40, layout.Lines[0].Width);
        Assert.Equal(8, layout.Lines[1].Width);
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void OptimalLineBreakingHandlesMixedFontsBidiTextAndRuby()
    {
        // Random paragraphs of Latin words at two sizes, Hebrew words of another font, and ruby bases of ideographs:
        // every line fits, the lines cover the text in order, no line ends inside a ruby base, and the room left at the
        // end of the lines is never more than with greedy breaking.
        var latin = new TextStyle(Boxes, 16);
        var large = new TextStyle(Boxes, 24);
        var hebrew = new TextStyle(Extended, 16);
        var ideographs = new TextStyle(Ideographs, 16);
        var annotations = new TextStyle(Ideographs, 8);
        var random = new Random(5113);
        for (var iteration = 0; iteration < 200; iteration++)
        {
            var builder = new RichTextBuilder();
            var rubyRanges = new List<(int Start, int End)>();
            var length = 0;
            var wordCount = random.Next(1, 30);
            for (var word = 0; word < wordCount; word++)
            {
                if (word > 0)
                {
                    builder.Append(" ", latin);
                    length++;
                }

                var letters = random.Next(1, 4);
                var kind = random.Next(4);
                var value = new string(Enumerable.Range(0, letters).Select(_ => kind switch
                {
                    2 => "\u05D0\u05D1\u05D2"[random.Next(3)],
                    3 => "\u4E00\u4E8C\u4E09"[random.Next(3)],
                    _ => "ABC"[random.Next(3)],
                }).ToArray());
                switch (kind)
                {
                    case 0:
                        builder.Append(value, latin);
                        break;

                    case 1:
                        builder.Append(value, large);
                        break;

                    case 2:
                        builder.Append(value, hebrew);
                        break;

                    default:
                        builder.AppendRuby(value, ideographs, "\u4E00\u4E00", annotations);
                        rubyRanges.Add((length, length + letters));
                        break;
                }

                length += letters;
            }

            var text = builder.Build();
            var width = random.Next(80, 201);
            var greedy = TextLayout.Create(text, new TextLayoutOptions { MaxWidth = width });
            var optimal = TextLayout.Create(text, new TextLayoutOptions { MaxWidth = width, LineBreakStrategy = TextLineBreakStrategy.Optimal });
            var position = 0;
            foreach (var line in optimal.Lines)
            {
                Assert.Equal(position, line.Start);
                Assert.True(line.Width <= width, $"{text.Text} in {width}: a line is {line.Width} pixels");
                position += line.Length;
                Assert.DoesNotContain(rubyRanges, range => position > range.Start && position < range.End);
            }

            Assert.Equal(text.Text.Length, position);
            Assert.True(GetRoom(optimal) <= GetRoom(greedy) + 1e-9, $"{text.Text} in {width}");

            double GetRoom(TextLayout layout)
            {
                var room = 0.0;
                for (var i = 0; i < layout.LineCount - 1; i++)
                {
                    room += (width - layout.Lines[i].Width) * (width - layout.Lines[i].Width);
                }

                return room;
            }
        }
    }

    [Fact]
    public void OptimalLineBreakingOfALongParagraphIsBounded()
    {
        // 40,000 break opportunities in a line that holds them all: each one could end a line, and choosing among all of
        // them would measure the rest of the paragraph from each one, 800 million characters. The work is capped: the
        // rest of the paragraph is broken greedily.
        var text = string.Concat(Enumerable.Repeat("B ", 40_000));
        var greedy = TextLayout.Create(text, Style, new TextLayoutOptions { MaxWidth = 1_000_000 });
        var optimal = TextLayout.Create(text, Style, new TextLayoutOptions { MaxWidth = 1_000_000, LineBreakStrategy = TextLineBreakStrategy.Optimal });
        Assert.Equal(1, optimal.LineCount);
        Assert.Equal(greedy.Lines, optimal.Lines);

        // In a narrow width, the work stays within the cap: the breaks are still chosen together, and leave less room
        // at the end of the lines than greedy breaking.
        text = string.Concat(Enumerable.Repeat("BBB BB BB BBBBB ", 2_000));
        greedy = TextLayout.Create(text, Style, new TextLayoutOptions { MaxWidth = 48 });
        optimal = TextLayout.Create(text, Style, new TextLayoutOptions { MaxWidth = 48, LineBreakStrategy = TextLineBreakStrategy.Optimal });
        Assert.True(GetRoom(optimal) < GetRoom(greedy));


        // With less work allowed than the breaks of a paragraph need, the paragraph is broken greedily: "BBB BB", "BB",
        // "BBBBB" instead of "BBB", "BB BB", "BBBBB"
        var options = new TextLayoutOptions { MaxWidth = 48, LineBreakStrategy = TextLineBreakStrategy.Optimal };
        Assert.Equal([0, 4, 10], TextLayout.Create("BBB BB BB BBBBB", Style, options).Lines.Select(line => line.Start));
        Internals.TextLayoutEngine.OptimalWorkLimitOnCurrentThread = 10;
        try
        {
            Assert.Equal([0, 7, 10], TextLayout.Create("BBB BB BB BBBBB", Style, options).Lines.Select(line => line.Start));
        }
        finally
        {
            Internals.TextLayoutEngine.OptimalWorkLimitOnCurrentThread = null;
        }

        static double GetRoom(TextLayout layout) => layout.Lines.Take(layout.LineCount - 1).Sum(line => (48 - line.Width) * (48 - line.Width));
    }

    [Theory]
    [InlineData("\u4E00\u4E8C\u4E09", 34, 0, false, false)]
    [InlineData("A\u00AD", 30, 0, false, false)]
    [InlineData("A\u00AD", 30, -1, false, false)]
    [InlineData("A\u00AD", 300, 0, false, true)]
    [InlineData("AB", 40, 0, true, false)]
    [InlineData("AB\u200B", 60, 0, false, false)]
    [InlineData("AAB\u200B", 60, -1, false, true)]
    [InlineData("\u05D0\u05D1", 40, 0, true, false)]
    public void TheWorkOfALayoutGrowsWithTheLengthOfItsText(string pattern, double width, double letterSpacing, bool breaksWords, bool isOptimal)
    {
        // Paragraphs of a few characters per line and without any space: ideographs, a word with a soft hyphen after each
        // letter, kerned letters cut anywhere. Each line reads the text near it, not the rest of the paragraph.
        var style = new TextStyle(Ideographs, 16) { LetterSpacing = letterSpacing };
        var options = new TextLayoutOptions
        {
            MaxWidth = width,
            OverflowWrap = breaksWords ? TextOverflowWrap.Anywhere : TextOverflowWrap.Normal,
            LineBreakStrategy = isOptimal ? TextLineBreakStrategy.Optimal : TextLineBreakStrategy.Greedy,
        };
        const int Length = 6000;
        var work = GetWork(Length);
        Assert.InRange(work, Length, 100 * Length);
        Assert.InRange(GetWork(4 * Length), Length, 5 * work);

        // The lines and the glyphs are those of the text shaped again for each line
        var text = GetText(600);
        TextSpan[] spans = [new TextSpan(0, text.Length, style)];
        var kept = TextLayoutEngine.Create(text, spans, options, 1, options.MaxWidth, options.MaxHeight);
        var shaped = TextLayoutEngine.Create(text, spans, options, 1, options.MaxWidth, options.MaxHeight, reusesShapedGlyphs: false);
        Assert.Equal(shaped.Lines, kept.Lines);
        Assert.Equal(shaped.Glyphs, kept.Glyphs);
        Assert.InRange(kept.Lines.Length, 10, 600);

        string GetText(int length) => string.Concat(Enumerable.Repeat(pattern, length / pattern.Length));

        long GetWork(int length)
        {
            TextLayoutEngine.WorkOnCurrentThread = 0;
            Assert.InRange(TextLayout.Create(GetText(length), style, options).LineCount, length / 100, length);
            return TextLayoutEngine.WorkOnCurrentThread;
        }
    }

    [Fact]
    public void ALongWordIsHyphenatedNearTheEndOfEachLineOnly()
    {
        // A word of many lines, cut anywhere because it is too long to be hyphenated: each line looks for the words that
        // start on it, not for the ones up to the next place to break.
        var style = new TextStyle(Boxes, 16) { Hyphenator = Hyphenator.Parse("a1a") };
        var options = new TextLayoutOptions { MaxWidth = 100, OverflowWrap = TextOverflowWrap.Anywhere, Hyphenation = TextHyphenation.Automatic };
        var work = GetWork(6000);
        Assert.InRange(GetWork(24_000), 6000, 5 * work);

        long GetWork(int length)
        {
            TextLayoutEngine.WorkOnCurrentThread = 0;
            _ = TextLayout.Create(new string('A', length), style, options);
            return TextLayoutEngine.WorkOnCurrentThread;
        }
    }

    [Fact]
    public void RightToLeftTextIsOrderedForDisplay()
    {
        var style = new TextStyle(Extended, 16);

        // Alef then bet, drawn as C (12 pixels) then A (16): bet is on the left of alef. The paragraph starts from the
        // right, where its lines are aligned.
        var layout = TextLayout.Create("\u05D0\u05D1", style);
        Assert.Equal(28, layout.Width);
        Assert.True(layout.Lines[0].IsRightToLeft);
        AssertRectangles(layout, new PointD(0, 0), A(0, 0), C(16, 0));
        layout = TextLayout.Create("\u05D0\u05D1", style, new TextLayoutOptions { MaxWidth = 40 });
        Assert.Equal(12, layout.Lines[0].X);
        AssertRectangles(layout, new PointD(0, 0), A(12, 0), C(28, 0));
        layout = TextLayout.Create("\u05D0\u05D1", style, new TextLayoutOptions { MaxWidth = 40, Alignment = TextAlignment.End });
        Assert.Equal(0, layout.Lines[0].X);

        // Hebrew inside a left-to-right paragraph: B, then the Hebrew letters from right to left, then B.
        layout = TextLayout.Create("B\u05D0\u05D1B", style);
        Assert.False(layout.Lines[0].IsRightToLeft);
        Assert.Equal(44, layout.Width);
        AssertRectangles(layout, new PointD(0, 0), B(0, 0), A(8, 0), C(24, 0), B(36, 0));

        // Latin inside a right-to-left paragraph keeps its order, and comes after (on the left of) the Hebrew before it.
        layout = TextLayout.Create("\u05D0 BA", style);
        Assert.True(layout.Lines[0].IsRightToLeft);
        AssertRectangles(layout, new PointD(0, 0), B(0, 0), A(8, 0), C(32, 0));

        // The direction of a paragraph can be imposed: the text keeps its order, the line starts from the right.
        layout = TextLayout.Create("BA", style, new TextLayoutOptions { Direction = TextDirection.RightToLeft, MaxWidth = 40 });
        Assert.True(layout.Lines[0].IsRightToLeft);
        AssertRectangles(layout, new PointD(0, 0), B(16, 0), A(24, 0));
        layout = TextLayout.Create("\u05D0\u05D1", style, new TextLayoutOptions { Direction = TextDirection.LeftToRight, MaxWidth = 40 });
        Assert.False(layout.Lines[0].IsRightToLeft);
        AssertRectangles(layout, new PointD(0, 0), A(0, 0), C(16, 0));
    }

    [Theory]
    [InlineData("\u2028", true)]
    [InlineData("\u000B", true)]
    [InlineData("\u000C", true)]
    [InlineData("\n", false)]
    [InlineData("\r", false)]
    [InlineData("\r\n", false)]
    [InlineData("\u0085", false)]
    [InlineData("\u2029", false)]
    public void OnlyAParagraphSeparatorResetsTheDirection(string lineBreak, bool keepsDirection)
    {
        var style = new TextStyle(Extended, 16);

        // Alef (C, 12 pixels), then B (8 pixels) on the next line. A line separator, a vertical tab and a form feed end
        // a line, not the right-to-left paragraph: B starts from the right. After a paragraph separator, B starts a
        // left-to-right paragraph.
        var layout = TextLayout.Create("\u05D0" + lineBreak + "B", style, new TextLayoutOptions { MaxWidth = 40 });
        Assert.Equal(2, layout.LineCount);
        Assert.True(layout.Lines[0].IsRightToLeft);
        Assert.Equal(keepsDirection, layout.Lines[1].IsRightToLeft);
        Assert.Equal(keepsDirection ? 32 : 0, layout.Lines[1].X);
        AssertRectangles(layout, new PointD(0, 0), C(28, 0), B(keepsDirection ? 32 : 0, 16));

        // The same with a left-to-right paragraph and a Hebrew letter on the next line
        layout = TextLayout.Create("B" + lineBreak + "\u05D0", style, new TextLayoutOptions { MaxWidth = 40 });
        Assert.False(layout.Lines[0].IsRightToLeft);
        Assert.Equal(!keepsDirection, layout.Lines[1].IsRightToLeft);
        AssertRectangles(layout, new PointD(0, 0), B(0, 0), C(keepsDirection ? 0 : 28, 16));
    }

    [Fact]
    public void TheLinesOfAParagraphThatALineSeparatorEndsKeepItsDirection()
    {
        var style = new TextStyle(Extended, 16);

        // The direction found at the first line holds until a line feed, and the empty line after a line separator at
        // the end of the text is right-to-left too.
        var layout = TextLayout.Create("\u05D0\u2028B\u000BB\nB\u2028", style, new TextLayoutOptions { MaxWidth = 40 });
        Assert.Equal([true, true, true, false, false], layout.Lines.Select(line => line.IsRightToLeft));
        layout = TextLayout.Create("\u05D0\u2028", style, new TextLayoutOptions { MaxWidth = 40 });
        Assert.Equal([true, true], layout.Lines.Select(line => line.IsRightToLeft));
        Assert.Equal(new RectangleD(40, 16, 0, 16), layout.GetCaretRectangle(2));

        // The space that ends the second line follows the direction of the paragraph (rule L1), not the direction of
        // the B around it: it is on the left of the B, at the end of the line. The line is 16 pixels wide.
        layout = TextLayout.Create("\u05D0\u2028B \u2028B", style, new TextLayoutOptions { MaxWidth = 40 });
        Assert.Equal(new TextLine(2, 3, 24, 16, 16, 16, 13, true), layout.Lines[1]);
        AssertRectangles(layout, new PointD(0, 0), C(28, 0), B(32, 16), B(32, 32));
    }

    [Fact]
    public void MirroredCharactersAreMirroredInRightToLeftText()
    {
        var style = new TextStyle(Extended, 16);

        // The parentheses are drawn as B (opening) and C (closing). Around a Hebrew letter, the opening parenthesis is on
        // the right and is drawn as a closing one.
        var layout = TextLayout.Create("(\u05D1)", style);
        Assert.Equal(36, layout.Width);
        AssertRectangles(layout, new PointD(0, 0), B(0, 0), A(8, 0), C(24, 0));

        // In left-to-right text, they are what they are.
        AssertRectangles(TextLayout.Create("(A)", style), new PointD(0, 0), B(0, 0), A(8, 0), C(24, 0));
    }

    [Fact]
    public void RightToLeftLinesAreWrappedAndTheirSpacesHangOnTheLeft()
    {
        var style = new TextStyle(Extended, 16);

        // Two words of two bet (drawn as A) with a space: 32, 8 and 32 pixels, in 40.
        var layout = TextLayout.Create("\u05D1\u05D1 \u05D1\u05D1", style, new TextLayoutOptions { MaxWidth = 40 });
        Assert.Equal(2, layout.LineCount);
        Assert.Equal(new TextLine(0, 3, 8, 0, 32, 16, 13, true), layout.Lines[0]);
        Assert.Equal(new TextLine(3, 2, 8, 16, 32, 16, 13, true), layout.Lines[1]);
        AssertRectangles(layout, new PointD(0, 0), A(8, 0), A(24, 0), A(8, 16), A(24, 16));
    }

    [Fact]
    public void LinesFollowEachOtherWhateverCutsThem()
    {
        // Cases found by the fuzzing of the text layout.
        var style = new TextStyle(Extended, 16);

        // An ellipsis on a line that has no character: the empty second paragraph, when the third one does not fit.
        var layout = TextLayout.Create("A\n\nA", style, new TextLayoutOptions { MaxLines = 2, Trimming = TextTrimming.Character, Ellipsis = "B" });
        Assert.True(layout.IsTruncated);
        Assert.Equal(new[] { new TextLine(0, 2, 0, 0, 16, 16, 13, false), new TextLine(2, 1, 0, 16, 8, 16, 13, false) }, layout.Lines);
        AssertRectangles(layout, new PointD(0, 0), A(0, 0), B(0, 16));

        // The same at the end of the text, where the empty line follows a line break, with spacing.
        layout = TextLayout.Create("A\n", new TextStyle(Extended, 16) { LetterSpacing = 2 }, new TextLayoutOptions { MaxHeight = 40, MaxWidth = 4, Wrapping = TextWrapping.NoWrap, Trimming = TextTrimming.Character, Ellipsis = "B" });
        Assert.Equal(2, layout.LineCount);
        Assert.Equal((0, 2, 2, 0), (layout.Lines[0].Start, layout.Lines[0].Length, layout.Lines[1].Start, layout.Lines[1].Length));

        // A trimmed line still holds the line break of its paragraph: the next line starts after it.
        layout = TextLayout.Create("AAAA\r\nA", style, new TextLayoutOptions { MaxWidth = 40, Wrapping = TextWrapping.NoWrap, Trimming = TextTrimming.Character, Ellipsis = "B" });
        Assert.Equal(new[] { new TextLine(0, 6, 0, 0, 40, 16, 13, false), new TextLine(6, 1, 0, 16, 16, 16, 13, false) }, layout.Lines);

        // A character and its mark in two spans that have their own fonts: each part uses the fonts of its span.
        var builder = new FontBuilder { CmapFormats = FontCmapFormats.Format4, UnitsPerEm = 1024, Ascender = 832, Descender = -192 };
        builder.AddGlyph(FontGlyph.Rectangle(256, 0, 0, 128, 128));
        builder.AddGlyph(FontGlyph.Rectangle(512, 0, 0, 512, 512), 'x');
        var other = FontTestSupport.Load(builder);
        var text = new RichTextBuilder()
            .Append("A", new TextStyle(new FontStack(other, other, Boxes), 16))
            .Append("\u0301", new TextStyle(Boxes, 16))
            .Build();
        layout = TextLayout.Create(text);
        Assert.Equal(1, layout.LineCount);
        Assert.Equal(16, layout.Width);
        Assert.False(layout.HasMissingGlyphs);
    }

    [Fact]
    public void TheSpansOfARichTextHaveTheirOwnPaintAndAreShapedTogether()
    {
        // Two letters of two colors: they are still a pair, kerned by -2 pixels.
        var text = new RichTextBuilder()
            .Append("A", new TextStyle(Boxes, 16) { Brush = Red })
            .Append("B", new TextStyle(Boxes, 16) { Brush = Blue })
            .Append("A", new TextStyle(Boxes, 16))
            .Build();
        Assert.Equal("ABA", text.Text);
        Assert.Equal(3, text.Spans.Count);
        Assert.Equal((1, 1), (text.Spans[1].Start, text.Spans[1].Length));

        var layout = TextLayout.Create(text);
        Assert.Equal(39, layout.Width);
        AssertRectangles(layout, new PointD(0, 0), (A(0, 0).Rectangle, Red), (B(14, 0).Rectangle, Blue), (A(23, 0).Rectangle, null));

        // Sizes: a line is as tall as its tallest font, and every glyph is on its baseline.
        text = new RichTextBuilder().Append("A", new TextStyle(Boxes, 16)).Append("A", new TextStyle(Boxes, 32)).Build();
        layout = TextLayout.Create(text);
        Assert.Equal(48, layout.Width);
        Assert.Equal(32, layout.Height);
        Assert.Equal(26, layout.Baseline);
        AssertRectangles(layout, new PointD(0, 0), (new RectangleD(2, 14, 12, 12), null), (new RectangleD(20, 2, 24, 24), null));

        // The texts of one style that follow each other are one span; an empty text adds nothing.
        var style = new TextStyle(Boxes, 16);
        text = new RichTextBuilder().Append("A", style).Append("", Style).Append("B", style).Build();
        Assert.Single(text.Spans);
        Assert.Equal(2, text.Spans[0].Length);
    }

    [Fact]
    public void DecorationsAreDrawnWithTheMetricsOfTheFont()
    {
        // The underline of the font is 1 pixel thick, 2 pixels under the baseline; its strikethrough is 1 pixel thick,
        // 4 pixels above; the line over the text is at the ascent. The baseline is at 13.
        var layout = TextLayout.Create("A A", new TextStyle(Boxes, 16) { Decorations = TextDecorations.Underline });
        AssertRectangles(layout, new PointD(0, 0), A(0, 0), A(24, 0), (new RectangleD(0, 15, 40, 1), null));
        Assert.Equal(RectangleD.FromLTRB(0, 1, 40, 16), layout.InkBounds);

        layout = TextLayout.Create("A", new TextStyle(Boxes, 16) { Decorations = TextDecorations.Strikethrough | TextDecorations.Overline, DecorationBrush = Red });
        AssertRectangles(layout, new PointD(0, 0), A(0, 0), (new RectangleD(0, 9, 16, 1), Red), (new RectangleD(0, 0, 16, 1), Red));

        // A decoration follows its span, on every line, without the spaces that hang at the end of a wrapped line.
        var text = new RichTextBuilder()
            .Append("B", new TextStyle(Boxes, 16))
            .Append("B B", new TextStyle(Boxes, 16) { Decorations = TextDecorations.Underline, Brush = Blue })
            .Build();
        layout = TextLayout.Create(text, new TextLayoutOptions { MaxWidth = 20 });
        Assert.Equal(2, layout.LineCount);
        AssertRectangles(
            layout,
            new PointD(0, 0),
            (B(0, 0).Rectangle, null),
            (B(8, 0).Rectangle, Blue),
            (new RectangleD(8, 15, 8, 1), Blue),
            (B(0, 16).Rectangle, Blue),
            (new RectangleD(0, 31, 8, 1), Blue));

        // The path of a layout has its decorations.
        layout = TextLayout.Create("A", new TextStyle(Boxes, 16) { Decorations = TextDecorations.Underline });
        Assert.Equal(RectangleD.FromLTRB(0, 1, 16, 16), layout.ToPath(new PointD(0, 0)).Bounds);
        Assert.Equal(Render(24, 20, canvas => canvas.FillText(White, layout, new PointD(1, 2))), Render(24, 20, canvas => canvas.Fill(White, layout.ToPath(new PointD(1, 2)))));
    }

    [Fact]
    public void GetOriginPutsAPointOfTheTextAtAnAnchor()
    {
        // "A" is 16 pixels wide and tall, its baseline is at 13, and its ink goes from (2, 1) to (14, 13)
        var layout = TextLayout.Create("A", Boxes, 16);
        var anchor = new PointD(100, 50);
        Assert.Equal(new PointD(100, 50), layout.GetOrigin(anchor, TextHorizontalAnchor.Left, TextVerticalAnchor.Top));
        Assert.Equal(new PointD(92, 42), layout.GetOrigin(anchor, TextHorizontalAnchor.Center, TextVerticalAnchor.Center));
        Assert.Equal(new PointD(84, 34), layout.GetOrigin(anchor, TextHorizontalAnchor.Right, TextVerticalAnchor.Bottom));
        Assert.Equal(new PointD(84, 37), layout.GetOrigin(anchor, TextHorizontalAnchor.Right, TextVerticalAnchor.Baseline));

        // The ink box puts the visible edges at the anchor; the baseline is the same
        Assert.Equal(new PointD(98, 49), layout.GetOrigin(anchor, TextHorizontalAnchor.Left, TextVerticalAnchor.Top, TextBounds.Ink));
        Assert.Equal(new PointD(92, 43), layout.GetOrigin(anchor, TextHorizontalAnchor.Center, TextVerticalAnchor.Center, TextBounds.Ink));
        Assert.Equal(new PointD(86, 37), layout.GetOrigin(anchor, TextHorizontalAnchor.Right, TextVerticalAnchor.Bottom, TextBounds.Ink));
        Assert.Equal(new PointD(86, 37), layout.GetOrigin(anchor, TextHorizontalAnchor.Right, TextVerticalAnchor.Baseline, TextBounds.Ink));

        // In a rectangle, the point of the text goes on the same point of the rectangle; a larger text overflows it
        var box = new RectangleD(10, 20, 100, 40);
        Assert.Equal(new PointD(52, 32), layout.GetOrigin(box, TextHorizontalAnchor.Center, TextVerticalAnchor.Center));
        Assert.Equal(new PointD(10, 44), layout.GetOrigin(box, TextHorizontalAnchor.Left, TextVerticalAnchor.Bottom));
        Assert.Equal(new PointD(94, 20), layout.GetOrigin(box, TextHorizontalAnchor.Right, TextVerticalAnchor.Top));
        Assert.Equal(new PointD(96, 19), layout.GetOrigin(box, TextHorizontalAnchor.Right, TextVerticalAnchor.Top, TextBounds.Ink));
        Assert.Equal(new PointD(10, 32), TextLayout.Create("AAAAAAAAAAAAAAAAAAAA", Boxes, 16).GetOrigin(new RectangleD(20, 20, 300, 40), TextHorizontalAnchor.Center, TextVerticalAnchor.Center));

        // The ink of "A" drawn in the middle of a rectangle is in its middle
        Assert.Equal(
            Render(120, 80, canvas => canvas.FillRectangle(White, new RectangleD(54, 34, 12, 12))),
            Render(120, 80, canvas => canvas.FillText(White, layout, layout.GetOrigin(box, TextHorizontalAnchor.Center, TextVerticalAnchor.Center, TextBounds.Ink))));

        // A layout that draws nothing is placed by its layout box
        var space = TextLayout.Create(" ", Boxes, 16);
        Assert.Equal(space.GetOrigin(anchor, TextHorizontalAnchor.Center, TextVerticalAnchor.Center), space.GetOrigin(anchor, TextHorizontalAnchor.Center, TextVerticalAnchor.Center, TextBounds.Ink));

        // A rectangle has no baseline, and neither has a vertical layout along y
        Assert.Throws<ArgumentException>("vertical", () => layout.GetOrigin(box, TextHorizontalAnchor.Left, TextVerticalAnchor.Baseline));
        var vertical = TextLayout.Create("\u4E00\u4E8C", new TextStyle(Ideographs, 16), Vertical());
        Assert.Throws<ArgumentException>("vertical", () => vertical.GetOrigin(anchor, TextHorizontalAnchor.Left, TextVerticalAnchor.Baseline));
        Assert.Equal(new PointD(92, 34), vertical.GetOrigin(anchor, TextHorizontalAnchor.Center, TextVerticalAnchor.Center));

        Assert.Throws<ArgumentOutOfRangeException>("horizontal", () => layout.GetOrigin(anchor, (TextHorizontalAnchor)3, TextVerticalAnchor.Top));
        Assert.Throws<ArgumentOutOfRangeException>("vertical", () => layout.GetOrigin(anchor, TextHorizontalAnchor.Left, (TextVerticalAnchor)4));
        Assert.Throws<ArgumentOutOfRangeException>("bounds", () => layout.GetOrigin(box, TextHorizontalAnchor.Left, TextVerticalAnchor.Top, (TextBounds)2));
        Assert.Throws<ArgumentException>("anchor", () => layout.GetOrigin(new PointD(double.NaN, 0), TextHorizontalAnchor.Left, TextVerticalAnchor.Top));
        Assert.Throws<ArgumentException>("box", () => layout.GetOrigin(new RectangleD(double.PositiveInfinity, 0, 1, 1), TextHorizontalAnchor.Left, TextVerticalAnchor.Top));
    }

    [Fact]
    public void GetInkBoundsContainsTheStrokeOfThePen()
    {
        // The ink of "A" goes from (2, 1) to (14, 13): a stroke reaches half its width further with round joins, and
        // as far as the limit of its miters (4 by default) with miters
        var layout = TextLayout.Create("A", Boxes, 16);
        Assert.Equal(RectangleD.FromLTRB(1, 0, 15, 14), layout.GetInkBounds(new Pen(White, 2) { LineJoin = LineJoin.Round }));
        Assert.Equal(RectangleD.FromLTRB(-2, -3, 18, 17), layout.GetInkBounds(new Pen(White, 2)));
        Assert.Equal(layout.InkBounds, layout.GetInkBounds(new Pen(White, 2) { Alignment = PenAlignment.Inside }));
        Assert.Equal(RectangleD.FromLTRB(0, -1, 16, 15), layout.GetInkBounds(new Pen(White, 2) { Alignment = PenAlignment.Outside, LineJoin = LineJoin.Round }));

        // Markers are drawn at the ends of open contours, which glyphs do not have: the path is stroked to know it
        var arrow = new Pen(White, 2) { LineJoin = LineJoin.Round, EndMarker = LineMarker.Arrow };
        Assert.Equal(RectangleD.FromLTRB(1, 0, 15, 14), layout.GetInkBounds(arrow));

        Assert.Equal(RectangleD.Empty, TextLayout.Create(" ", Boxes, 16).GetInkBounds(new Pen(White, 2)));
        Assert.Throws<ArgumentNullException>("pen", () => layout.GetInkBounds(null!));

        // What the pen paints is inside: nothing is painted around the bounds
        var pen = new Pen(White, 3);
        var origin = new PointD(10, 10);
        var bounds = layout.GetInkBounds(pen).Offset(origin.X, origin.Y);
        Assert.Equal(
            Render(40, 40, canvas => canvas.Clip(bounds, clipped => clipped.StrokeText(pen, layout, origin))),
            Render(40, 40, canvas => canvas.StrokeText(pen, layout, origin)));
    }

    [Fact]
    public void SpacingIsAddedToLettersAndWords()
    {
        // 4 pixels after each letter: the second A is 20 pixels after the first, and the text is 40 pixels wide.
        var layout = TextLayout.Create("AA", new TextStyle(Boxes, 16) { LetterSpacing = 4 });
        Assert.Equal(40, layout.Width);
        AssertRectangles(layout, new PointD(0, 0), A(0, 0), A(20, 0));

        // 8 pixels more for each space between words; negative values tighten.
        layout = TextLayout.Create("A A", new TextStyle(Boxes, 16) { WordSpacing = 8 });
        Assert.Equal(48, layout.Width);
        AssertRectangles(layout, new PointD(0, 0), A(0, 0), A(32, 0));
        layout = TextLayout.Create("AA", new TextStyle(Boxes, 16) { LetterSpacing = -2 });
        AssertRectangles(layout, new PointD(0, 0), A(0, 0), A(14, 0));

        // Spacing counts when lines are wrapped.
        Assert.Equal(2, TextLayout.Create("AA", new TextStyle(Boxes, 16) { LetterSpacing = 4 }, new TextLayoutOptions { MaxWidth = 39, OverflowWrap = TextOverflowWrap.Anywhere }).LineCount);
    }

    [Fact]
    public void FeaturesOfTheStyleAreApplied()
    {
        // The kerning of the pair A B, turned off; the last setting of a feature wins.
        Assert.Equal(22, TextLayout.Create("AB", new TextStyle(Boxes, 16)).Width);
        Assert.Equal(24, TextLayout.Create("AB", new TextStyle(Boxes, 16) { Features = [new FontFeature("kern", 0)] }).Width);
        Assert.Equal(22, TextLayout.Create("AB", new TextStyle(Boxes, 16) { Features = [new FontFeature("kern", 0), new FontFeature("kern")] }).Width);

        var feature = new FontFeature("liga", 0);
        Assert.Equal(("liga", 0), (feature.Tag, feature.Value));
        Assert.Equal("liga=0", feature.ToString());
        Assert.Equal(new FontFeature("liga", 0), feature);
        Assert.True(feature != new FontFeature("liga"));
        Assert.Equal(feature.GetHashCode(), new FontFeature("liga", 0).GetHashCode());
        Assert.Throws<ArgumentNullException>("tag", () => new FontFeature(null!));
        Assert.Throws<ArgumentException>("tag", () => new FontFeature("lig"));
        Assert.Throws<ArgumentException>("tag", () => new FontFeature("lig\u00E9"));
        Assert.Throws<ArgumentOutOfRangeException>("value", () => new FontFeature("liga", -1));
        Assert.Throws<ArgumentOutOfRangeException>("value", () => new FontFeature("liga", 65536));
    }

    [Fact]
    public void TheLanguageOfAStyleSelectsTheLanguageSystemOfTheFont()
    {
        // The font has a language system for Serbian, whose feature replaces A by four A; its default language system
        // has no feature.
        var font = FontTestSupport.Load(FontSamples.Languages(["SRB "]));
        Assert.Equal(16, TextLayout.Create("A", new TextStyle(font, 16)).Width);
        Assert.Equal(64, TextLayout.Create("A", new TextStyle(font, 16) { Language = "sr" }).Width);
        Assert.Equal(64, TextLayout.Create("A", new TextStyle(font, 16) { Language = "SR-Cyrl-RS" }).Width);
        Assert.Equal("sr-Latn", new TextStyle(font, 16) { Language = "sr-Latn" }.Language);

        // A language the font has no language system for, or the registry of OpenType no tag for, changes nothing.
        Assert.Equal(16, TextLayout.Create("A", new TextStyle(font, 16) { Language = "fr" }).Width);
        Assert.Equal(16, TextLayout.Create("A", new TextStyle(font, 16) { Language = "und" }).Width);

        // Each span is shaped in its own language.
        var text = new RichTextBuilder()
            .Append("A", new TextStyle(font, 16) { Language = "sr" })
            .Append("A", new TextStyle(font, 16))
            .Append("A", new TextStyle(font, 16) { Language = "srp" })
            .Build();
        Assert.Equal(64 + 16 + 64, TextLayout.Create(text).Width);
    }

    [Fact]
    public void TextThatDoesNotFitIsCutAndTrimmed()
    {
        var style = new TextStyle(Extended, 16);

        // Six A on a line of 60 pixels that is not wrapped. The font has no ellipsis: three periods, drawn as hyphens of
        // 8 pixels. Two A and the ellipsis are 56 pixels.
        var layout = TextLayout.Create("AAAAAA", style, new TextLayoutOptions { MaxWidth = 60, Wrapping = TextWrapping.NoWrap, Trimming = TextTrimming.Character });
        Assert.True(layout.IsTruncated);
        Assert.Equal(56, layout.Width);
        Assert.Equal(new TextLine(0, 6, 0, 0, 56, 16, 13, false), layout.Lines[0]);
        AssertRectangles(layout, new PointD(0, 0), A(0, 0), A(16, 0), Hyphen(32, 0), Hyphen(40, 0), Hyphen(48, 0));

        // Without trimming, the line overflows and nothing is cut.
        layout = TextLayout.Create("AAAAAA", style, new TextLayoutOptions { MaxWidth = 60, Wrapping = TextWrapping.NoWrap });
        Assert.False(layout.IsTruncated);
        Assert.Equal(96, layout.Width);

        // The ellipsis can be another text, here a B of 8 pixels, and the line can be cut after a word. "A AA" is 56
        // pixels: with the B it does not fit, so the line is cut after the first word, or, by character, after "A A"
        // (40 pixels). The space before the ellipsis is dropped.
        layout = TextLayout.Create("A AA AA", style, new TextLayoutOptions { MaxWidth = 60, Wrapping = TextWrapping.NoWrap, Trimming = TextTrimming.Word, Ellipsis = "B" });
        Assert.True(layout.IsTruncated);
        AssertRectangles(layout, new PointD(0, 0), A(0, 0), B(16, 0));
        layout = TextLayout.Create("A AA AA", style, new TextLayoutOptions { MaxWidth = 60, Wrapping = TextWrapping.NoWrap, Trimming = TextTrimming.Character, Ellipsis = "B" });
        AssertRectangles(layout, new PointD(0, 0), A(0, 0), A(24, 0), B(40, 0));

        // A number of lines: the text after is not in the layout, and the last line can end with the ellipsis.
        layout = TextLayout.Create("A\nA\nA", style, new TextLayoutOptions { MaxLines = 2 });
        Assert.True(layout.IsTruncated);
        Assert.Equal(2, layout.LineCount);
        Assert.Equal(32, layout.Height);
        AssertRectangles(layout, new PointD(0, 0), A(0, 0), A(0, 16));
        layout = TextLayout.Create("A\nA\nA", style, new TextLayoutOptions { MaxLines = 2, Trimming = TextTrimming.Character, Ellipsis = "B" });
        Assert.Equal(2, layout.LineCount);
        AssertRectangles(layout, new PointD(0, 0), A(0, 0), A(0, 16), B(16, 16));
        Assert.False(TextLayout.Create("A\nA", style, new TextLayoutOptions { MaxLines = 2, Trimming = TextTrimming.Character }).IsTruncated);

        // A height: the lines that do not fit are left out, except the first one.
        layout = TextLayout.Create("A\nA\nA", style, new TextLayoutOptions { MaxHeight = 40 });
        Assert.True(layout.IsTruncated);
        Assert.Equal(2, layout.LineCount);
        layout = TextLayout.Create("A\nA", style, new TextLayoutOptions { MaxHeight = 5 });
        Assert.Equal(1, layout.LineCount);
        Assert.True(layout.IsTruncated);
        Assert.False(TextLayout.Create("A\nA", style, new TextLayoutOptions { MaxHeight = 32 }).IsTruncated);

        // Wrapped lines and a number of lines: "A A A" in 30 pixels is three lines; two are kept.
        layout = TextLayout.Create("A A A", style, new TextLayoutOptions { MaxWidth = 30, MaxLines = 2, Trimming = TextTrimming.Character, Ellipsis = "B" });
        Assert.Equal(2, layout.LineCount);
        AssertRectangles(layout, new PointD(0, 0), A(0, 0), A(0, 16), B(16, 16));
    }

    [Fact]
    public void TheSpacesThatEndATextDoNotCutIt()
    {
        // Two A are 32 pixels, in 34. The spaces after them count in the width of the line, and draw nothing.
        var style = new TextStyle(Extended, 16);
        foreach (var wrapping in new[] { TextWrapping.Wrap, TextWrapping.NoWrap })
        {
            foreach (var alignment in new[] { TextAlignment.Start, TextAlignment.Center, TextAlignment.End })
            {
                var options = new TextLayoutOptions { MaxWidth = 34, Wrapping = wrapping, Trimming = TextTrimming.Character, Alignment = alignment };
                var layout = TextLayout.Create("AA  ", style, options);
                Assert.False(layout.IsTruncated);
                Assert.Equal(48, layout.Width);
                AssertRectangles(layout, new PointD(0, 0), A(0, 0), A(16, 0));

                // The spaces before a line break, and the ones of a right-to-left text, which hang on its left
                layout = TextLayout.Create("AA  \nA ", style, options);
                Assert.False(layout.IsTruncated);
                Assert.Equal(2, layout.LineCount);
                layout = TextLayout.Create("\u05D1\u05D1  ", style, options);
                Assert.False(layout.IsTruncated);
                Assert.Equal(-14, layout.Lines[0].X);
                AssertRectangles(layout, new PointD(0, 0), A(2, 0), A(18, 0));
            }

            // Text that does not fit without its spaces is cut as before
            var cut = TextLayout.Create("AAA  ", style, new TextLayoutOptions { MaxWidth = 34, Wrapping = wrapping, Trimming = TextTrimming.Character, Ellipsis = "B" });
            Assert.True(cut.IsTruncated);
            AssertRectangles(cut, new PointD(0, 0), A(0, 0), B(16, 0));
        }

        // A tabulation that ends a line hangs too
        Assert.False(TextLayout.Create("AA\t", style, new TextLayoutOptions { MaxWidth = 34, Trimming = TextTrimming.Character }).IsTruncated);
    }

    [Fact]
    public void AnEllipsisEndsItsLineWhateverTheDirectionOfTheTextBeforeIt()
    {
        // The font has no ellipsis: three periods, drawn as hyphens of 8 pixels. B, a space, alef (C) and bet (A), then the
        // ellipsis, on the right of the Hebrew word: 68 pixels.
        var style = new TextStyle(Extended, 16);
        var layout = TextLayout.Create("B \u05D0\u05D1 AAAAAA", style, new TextLayoutOptions { MaxWidth = 70, Wrapping = TextWrapping.NoWrap, Trimming = TextTrimming.Character });
        Assert.True(layout.IsTruncated);
        Assert.Equal(68, layout.Width);
        AssertRectangles(layout, new PointD(0, 0), B(0, 0), A(16, 0), C(32, 0), Hyphen(44, 0), Hyphen(52, 0), Hyphen(60, 0));

        // The same text with a typed ellipsis
        var typed = TextLayout.Create("B \u05D0\u05D1...", style);
        AssertRectangles(typed, new PointD(0, 0), B(0, 0), A(16, 0), C(32, 0), Hyphen(44, 0), Hyphen(52, 0), Hyphen(60, 0));

        // A right-to-left line cut after a Latin word: the ellipsis is on the left of the word
        layout = TextLayout.Create("\u05D1 B AAAAAA", style, new TextLayoutOptions { MaxWidth = 60, Wrapping = TextWrapping.NoWrap, Trimming = TextTrimming.Character });
        Assert.True(layout.Lines[0].IsRightToLeft);
        AssertRectangles(layout, new PointD(0, 0), Hyphen(4, 0), Hyphen(12, 0), Hyphen(20, 0), B(28, 0), A(44, 0));

        // An ellipsis made of letters keeps their order in a right-to-left line
        layout = TextLayout.Create("\u05D1\u05D1\u05D1\u05D1", style, new TextLayoutOptions { MaxWidth = 40, Wrapping = TextWrapping.NoWrap, Trimming = TextTrimming.Character, Ellipsis = "BC" });
        AssertRectangles(layout, new PointD(0, 0), B(4, 0), C(12, 0), A(24, 0));

        // A hyphen is part of the word it cuts: on the right of a Latin word, whatever the direction of the line
        layout = TextLayout.Create("\u05D1 AA\u00ADAA", style, new TextLayoutOptions { MaxWidth = 66 });
        Assert.Equal(2, layout.LineCount);
        AssertRectangles(layout, new PointD(0, 0), A(2, 0), A(18, 0), Hyphen(34, 0), A(50, 0), A(34, 16), A(50, 16));

        // The text a line that is cut leaves out after a placeholder is marked too
        var text = new RichTextBuilder().Append("A", style).AppendPlaceholder(16, 10, 10, style).Append("AAAA", style).Build();
        layout = TextLayout.Create(text, new TextLayoutOptions { MaxWidth = 42, Wrapping = TextWrapping.NoWrap, Trimming = TextTrimming.Character, Ellipsis = "B" });
        AssertRectangles(layout, new PointD(0, 0), A(0, 0), B(32, 0));
    }

    [Fact]
    public void WhatALineAddsIsDrawnWithAFontThatHasIt()
    {
        // A font that only has an emoji and the letter z, 16 and 8 pixels wide, after the boxes font
        var builder = new FontBuilder { CmapFormats = FontCmapFormats.Format12, UnitsPerEm = 1024, Ascender = 832, Descender = -192, FamilyName = "Emoji" };
        builder.AddGlyph(FontGlyph.Rectangle(256, 0, 0, 128, 128));
        builder.AddGlyph(FontGlyph.Rectangle(1024, 0, 0, 1024, 512));
        builder.AddGlyph(FontGlyph.Rectangle(512, 0, 0, 512, 512), 'z');
        builder.CharacterMap[0x1F600] = 1;
        var stack = new FontStack(Extended, FontTestSupport.Load(builder));
        var style = new TextStyle(stack, 16);

        // A and an emoji are 32 pixels, the three periods of the first font 24. A second emoji does not fit.
        var options = new TextLayoutOptions { MaxWidth = 60, Wrapping = TextWrapping.NoWrap, Trimming = TextTrimming.Character };
        var layout = TextLayout.Create("A\U0001F600\U0001F600\U0001F600\U0001F600", style, options);
        Assert.True(layout.IsTruncated);
        Assert.False(layout.HasMissingGlyphs);
        Assert.Equal(56, layout.Width);
        AssertRectangles(layout, new PointD(0, 0), A(0, 0), (new RectangleD(16, 5, 16, 8), null), Hyphen(32, 0), Hyphen(40, 0), Hyphen(48, 0));

        // Each character of an ellipsis has the font that has it
        layout = TextLayout.Create("AAAAAA", style, new TextLayoutOptions { MaxWidth = 60, Wrapping = TextWrapping.NoWrap, Trimming = TextTrimming.Character, Ellipsis = "B\U0001F600z" });
        Assert.False(layout.HasMissingGlyphs);
        Assert.Equal(48, layout.Width);
        AssertRectangles(layout, new PointD(0, 0), A(0, 0), B(16, 0), (new RectangleD(24, 5, 16, 8), null), (new RectangleD(40, 5, 8, 8), null));

        // A word of the second font, which has no hyphen: two letters and the hyphen of the first font are 24 pixels
        var hyphenator = Hyphenator.Parse("z1z", options: new HyphenatorOptions { LeftHyphenMin = 1, RightHyphenMin = 1 });
        layout = TextLayout.Create("zzzz", new TextStyle(stack, 16) { Hyphenator = hyphenator }, new TextLayoutOptions { MaxWidth = 28, Hyphenation = TextHyphenation.Automatic });
        Assert.False(layout.HasMissingGlyphs);
        Assert.Equal(2, layout.LineCount);
        Assert.Equal(24, layout.Lines[0].Width);

        // The style of the ellipsis is the one of the text before it, not of the text that was cut
        var text = new RichTextBuilder()
            .Append("A\U0001F600", new TextStyle(stack, 16) { Brush = Red })
            .Append("\U0001F600\U0001F600", new TextStyle(stack, 16) { Brush = Blue })
            .Build();
        layout = TextLayout.Create(text, options);
        AssertRectangles(layout, new PointD(0, 0), (A(0, 0).Rectangle, Red), (new RectangleD(16, 5, 16, 8), Red), (Hyphen(32, 0).Rectangle, Red), (Hyphen(40, 0).Rectangle, Red), (Hyphen(48, 0).Rectangle, Red));
    }

    [Fact]
    public void WhatALineAddsIsNoPlaceOfTheText()
    {
        // Two A and three periods of 8 pixels: the text that was cut takes no room after the second A
        var style = new TextStyle(Extended, 16);
        var options = new TextLayoutOptions { MaxWidth = 60, Wrapping = TextWrapping.NoWrap, Trimming = TextTrimming.Character };
        var layout = TextLayout.Create("AAAAAA", style, options);
        Assert.Equal([0.0, 16, 32, 32, 32, 32, 32], Enumerable.Range(0, 7).Select(index => layout.GetCaretRectangle(index).X));
        Assert.Equal(new TextHit(0, 1, 1, isTrailing: false, isInside: true), layout.HitTest(new PointD(20, 3)));
        Assert.Equal(new TextHit(0, 1, 1, isTrailing: true, isInside: true), layout.HitTest(new PointD(30, 3)));
        Assert.Equal(new TextHit(0, 1, 1, isTrailing: true, isInside: false), layout.HitTest(new PointD(45, 3)));
        Assert.Equal([new RectangleD(16, 0, 16, 16)], layout.GetSelectionRectangles(1, 1));
        Assert.Equal([new RectangleD(0, 0, 32, 16)], layout.GetSelectionRectangles(0, 6));
        Assert.Empty(layout.GetSelectionRectangles(2, 4));

        // From right to left, the ellipsis is on the left: four periods of the text and the box start at 4
        layout = TextLayout.Create("\u05D1\u05D1\u05D1\u05D1\u05D1\u05D1", style, options);
        AssertRectangles(layout, new PointD(0, 0), Hyphen(4, 0), Hyphen(12, 0), Hyphen(20, 0), A(28, 0), A(44, 0));
        Assert.Equal([60.0, 44, 28, 28, 28, 28, 28], Enumerable.Range(0, 7).Select(index => layout.GetCaretRectangle(index).X));
        Assert.Equal(new TextHit(0, 1, 1, isTrailing: true, isInside: false), layout.HitTest(new PointD(10, 3)));
        Assert.Equal([new RectangleD(28, 0, 32, 16)], layout.GetSelectionRectangles(0, 6));

        // A line without room for a character only has the ellipsis
        layout = TextLayout.Create("AAAA", style, new TextLayoutOptions { MaxWidth = 10, Wrapping = TextWrapping.NoWrap, Trimming = TextTrimming.Character, Ellipsis = "B" });
        AssertRectangles(layout, new PointD(0, 0), B(0, 0));
        Assert.Equal(new TextHit(0, 0, 0, isTrailing: false, isInside: false), layout.HitTest(new PointD(3, 3)));
        Assert.Empty(layout.GetSelectionRectangles(0, 4));

        // The hyphen of a word that is cut
        layout = TextLayout.Create("AA\u00ADAA", style, new TextLayoutOptions { MaxWidth = 44 });
        Assert.Equal([new RectangleD(0, 0, 32, 16)], layout.GetSelectionRectangles(0, 3));
        Assert.Equal(new RectangleD(32, 0, 0, 16), layout.GetCaretRectangle(2));
        Assert.Equal(new RectangleD(0, 16, 0, 16), layout.GetCaretRectangle(3));
    }

    [Theory]
    [InlineData("\u00AD")]
    [InlineData("\u200B")]
    [InlineData("\u200E")]
    [InlineData("\u2060")]
    [InlineData("\uFEFF")]
    public void LetterSpacingIgnoresTheCharactersThatDrawNothing(string character)
    {
        var style = new TextStyle(Extended, 16) { LetterSpacing = 4 };
        var layout = TextLayout.Create("A" + character + "A", style);
        Assert.Equal(40, layout.Width);
        AssertRectangles(layout, new PointD(0, 0), A(0, 0), A(20, 0));

        layout = TextLayout.Create("\u05D1" + character + "\u05D1", style, new TextLayoutOptions { Direction = TextDirection.RightToLeft });
        Assert.Equal(40, layout.Width);
        AssertRectangles(layout, new PointD(0, 0), A(4, 0), A(24, 0));
    }

    [Fact]
    public void AHyphenIsMeasuredAsItIsDrawnInASpacedText()
    {
        // Two A with their spacing, and the hyphen, which has none: 48 pixels
        var style = new TextStyle(Extended, 16) { LetterSpacing = 4 };
        var layout = TextLayout.Create("AA\u00ADAA", style, new TextLayoutOptions { MaxWidth = 48 });
        Assert.Equal(2, layout.LineCount);
        Assert.Equal(48, layout.Lines[0].Width);
        AssertRectangles(layout, new PointD(0, 0), A(0, 0), A(20, 0), Hyphen(40, 0), A(0, 16), A(20, 16));
        Assert.Equal(1, TextLayout.Create("AA\u00ADAA", style, new TextLayoutOptions { MaxWidth = 47 }).LineCount);
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void ATextFitsInItsMeasuredWidth()
    {
        // The width of a line is the sum of its advances in display order, and lines are broken by adding them in the order
        // of the text: the rounding of the two sums differs.
        var fonts = FixtureRoot.GetDirectory() / "fonts";
        var stack = new FontStack(Font.Load(fonts / "noto-sans" / "NotoSans-Regular.subset.ttf"), Font.Load(fonts / "noto-sans-hebrew" / "NotoSansHebrew-Regular.ttf"));
        var random = new Random(7038);
        for (var iteration = 0; iteration < 400; iteration++)
        {
            var words = Enumerable.Range(0, random.Next(2, 9)).Select(_ => new string([.. Enumerable.Range(0, random.Next(1, 9)).Select(_ => (char)(iteration % 3 != 0 || random.Next(4) == 0 ? 0x05D0 + random.Next(27) : 'a' + random.Next(26)))]));
            var text = string.Join(' ', words);
            var style = new TextStyle(stack, iteration % 2 == 0 ? 13.3 : 14.7);
            var indent = iteration % 5 == 0 ? 13.3 : 0;
            var width = TextLayout.Create(text, style, new TextLayoutOptions { FirstLineIndent = indent }).Width;
            foreach (var strategy in new[] { TextLineBreakStrategy.Greedy, TextLineBreakStrategy.Optimal })
            {
                var layout = TextLayout.Create(text, style, new TextLayoutOptions { MaxWidth = width, FirstLineIndent = indent, LineBreakStrategy = strategy, Trimming = TextTrimming.Character });
                Assert.Equal(1, layout.LineCount, text);
                Assert.False(layout.IsTruncated, text);
            }

            Assert.Equal(1, TextLayout.CreateToFit(text, style, width, 1000).Scale, 1e-12);
        }
    }

    [Theory]
    [InlineData(TextAlignment.Start)]
    [InlineData(TextAlignment.Center)]
    [InlineData(TextAlignment.End)]
    [InlineData(TextAlignment.Justify)]
    public void ALineHasOneRectanglePerDecoration(TextAlignment alignment)
    {
        var font = Font.Load(FixtureRoot.GetDirectory() / "fonts" / "noto-sans" / "NotoSans-Regular.subset.ttf");
        var style = new TextStyle(font, 13.3) { Decorations = TextDecorations.Underline, BackgroundBrush = Blue };
        var text = string.Concat(Enumerable.Repeat("The quick brown fox jumps over the lazy dog. ", 8)).TrimEnd();
        var layout = TextLayoutEngine.Create(text, [new TextSpan(0, text.Length, style)], new TextLayoutOptions { MaxWidth = 203.7, Alignment = alignment });
        Assert.HasCountGreaterThan(5, layout.Lines);
        Assert.HasCount(layout.Lines.Length, layout.Decorations);
        Assert.HasCount(layout.Lines.Length, layout.Backgrounds);
        for (var i = 0; i < layout.Lines.Length; i++)
        {
            Assert.Equal(layout.Lines[i].X, layout.Decorations[i].X, 1e-9);
            Assert.Equal(layout.Lines[i].Width, layout.Decorations[i].Width, 1e-9);
        }
    }

    [Fact]
    public void ATextOfManyBrushesAndPlaceholdersKeepsEachOfThem()
    {
        var brushes = Enumerable.Range(0, 60).Select(i => i % 7 == 3 ? null : new SolidBrush(new Rgba32((byte)(100 + i), 0, 0))).ToArray();
        var builder = new RichTextBuilder();
        foreach (var index in Enumerable.Range(0, 60).Concat(Enumerable.Range(0, 60).Reverse()))
        {
            builder.Append("B", new TextStyle(Boxes, 16) { Brush = brushes[index] });
            builder.AppendPlaceholder(1 + index, 4, 4, Style);
        }

        var text = builder.Build();
        var layout = TextLayoutEngine.Create(text.Text, text.SpanList.ToArray(), new TextLayoutOptions());
        Assert.Equal(brushes.Distinct(), layout.Brushes);
        Assert.Equal(brushes.Concat(brushes.Reverse()), layout.Runs.SelectMany(run => Enumerable.Repeat(layout.Brushes[run.Brush], run.Count)));
        Assert.Equal(Enumerable.Range(0, 60).Concat(Enumerable.Range(0, 60).Reverse()).Select(index => 1.0 + index), layout.Placeholders.Select(placeholder => placeholder.Width));
    }

    [Fact]
    public void ACharacterIsDrawnWithTheFirstFontOfTheStackThatHasIt()
    {
        // A font that only has A, as a square of 8 pixels on the baseline, before the boxes font.
        var builder = new FontBuilder { CmapFormats = FontCmapFormats.Format4, UnitsPerEm = 1024, Ascender = 832, Descender = -192, FamilyName = "Squares" };
        builder.AddGlyph(FontGlyph.Rectangle(256, 0, 0, 128, 128));
        builder.AddGlyph(FontGlyph.Rectangle(512, 0, 0, 512, 512), 'A');
        var squares = FontTestSupport.Load(builder);
        var stack = new FontStack(squares, Boxes);
        Assert.Same(squares, stack.Primary);
        Assert.Equal(new[] { squares, Boxes }, stack.Fonts);

        var layout = TextLayout.Create("AB", new TextStyle(stack, 16));
        Assert.False(layout.HasMissingGlyphs);
        Assert.Equal(16, layout.Width);
        AssertRectangles(layout, new PointD(0, 0), (new RectangleD(0, 5, 8, 8), null), (B(8, 0).Rectangle, null));

        // A character no font has: the missing glyph of the primary font, a square of 2 pixels.
        layout = TextLayout.Create("AZ", new TextStyle(stack, 16));
        Assert.True(layout.HasMissingGlyphs);
        AssertRectangles(layout, new PointD(0, 0), (new RectangleD(0, 5, 8, 8), null), (new RectangleD(8, 11, 2, 2), null));

        // A mark goes with its base: the font of a character and its marks is one font. The first font has neither the
        // composed character nor the mark; the second one has the composed character.
        layout = TextLayout.Create("A\u0301", new TextStyle(stack, 16));
        Assert.False(layout.HasMissingGlyphs);
        Assert.Equal(16, layout.Width);

        // A font converts to a stack of one font.
        FontStack single = Boxes;
        Assert.Same(Boxes, single.Primary);
        Assert.Single(single.Fonts);
        Assert.Same(Boxes, FontStack.FromFont(Boxes).Primary);
        Assert.Throws<ArgumentNullException>("primary", () => new FontStack(null!));
        Assert.Throws<ArgumentNullException>("fallbacks", () => new FontStack(Boxes, squares, null!));
    }

    [Fact]
    public void AnEmojiIsDrawnWithAFontOfItsPresentation()
    {
        // Two fonts that have the same characters: a font without colors, whose glyphs are 8 pixels wide, and a font
        // with color glyphs, 16 pixels wide. U+2764 (heavy black heart), U+261D (index pointing up), the copyright sign
        // and the digits are emoji characters that are text by default; U+1F600 (grinning face) is an emoji by default.
        int[] characters = [0x2764, 0x261D, 0x00A9, '1', 0x1F600, 0x1F3FD, 0x1F468, 0x1F469];
        var textBuilder = new FontBuilder { CmapFormats = FontCmapFormats.Format12, UnitsPerEm = 1024, Ascender = 832, Descender = -192, FamilyName = "Text" };
        textBuilder.AddGlyph(FontGlyph.Rectangle(256, 0, 0, 128, 128));
        textBuilder.AddGlyph(FontGlyph.Rectangle(512, 0, 0, 512, 512), 'A');
        var colorBuilder = FontSamples.ColorBoxes();
        colorBuilder.CmapFormats = FontCmapFormats.Format12;
        foreach (var character in characters)
        {
            textBuilder.CharacterMap[character] = 1;
            colorBuilder.CharacterMap[character] = FontSamples.ColorA;
        }

        var text = FontTestSupport.Load(textBuilder);
        var color = FontTestSupport.Load(colorBuilder);
        Assert.False(text.HasColorGlyphs);
        Assert.True(color.HasColorGlyphs);
        var textFirst = new TextStyle(new FontStack(text, color), 16);
        var colorFirst = new TextStyle(new FontStack(color, text), 16);

        // Without a selector, a character that is text by default is drawn with the first font that has it.
        Assert.Equal(8, TextLayout.Create("\u2764", textFirst).Width);
        Assert.Equal(16, TextLayout.Create("\u2764", colorFirst).Width);
        Assert.Equal(8, TextLayout.Create("\u00A9", textFirst).Width);
        Assert.Equal(8, TextLayout.Create("1", textFirst).Width);

        // The emoji presentation selector asks for a font with colors, the text presentation selector for one without.
        Assert.Equal(16, TextLayout.Create("\u2764\uFE0F", textFirst).Width);
        Assert.Equal(16, TextLayout.Create("\u00A9\uFE0F", textFirst).Width);
        Assert.Equal(8, TextLayout.Create("\u2764\uFE0E", colorFirst).Width);
        Assert.Equal(8, TextLayout.Create("\U0001F600\uFE0E", colorFirst).Width);

        // A character that is an emoji by default, and the emoji sequences (a skin tone, characters joined by a zero
        // width joiner), are drawn with a font that has colors. These fonts have no ligature: each character of a
        // sequence has its glyph.
        Assert.Equal(16, TextLayout.Create("\U0001F600", textFirst).Width);
        Assert.Equal(32, TextLayout.Create("\u261D\U0001F3FD", textFirst).Width);
        Assert.Equal(8, TextLayout.Create("\u261D", textFirst).Width);
        Assert.Equal(32, TextLayout.Create("\U0001F468\u200D\U0001F469", textFirst).Width);

        // Each cluster has its font: a letter, an emoji, a letter.
        Assert.Equal(8 + 16 + 8, TextLayout.Create("A\U0001F600A", textFirst).Width);

        // The presentation is a preference, not a requirement: without a font of that kind that has the character, the
        // stack is searched in its order.
        Assert.Equal(8, TextLayout.Create("\U0001F600", new TextStyle(new FontStack(text, Boxes), 16)).Width);
        Assert.Equal(16, TextLayout.Create("\u2764\uFE0E", new TextStyle(new FontStack(color, Boxes), 16)).Width);

        // A selector after a character that is no emoji says nothing.
        Assert.Equal(8, TextLayout.Create("A\uFE0F", textFirst).Width);
    }

    [Fact]
    public void TheInstalledFontOfALongClusterIsNotKept()
    {
        // A star followed by 31 marks is kept; by 32 marks, longer than the clusters a text needs, it is looked for again
        using var directory = new TemporaryFontDirectory();
        directory.Write("symbols.ttf", CreateCoveringFont("Bbb Symbols", advance: 640, characters: [0x2605]));
        var fallback = new FontStack(Boxes).WithInstalledFallback(SystemFontCollection.Create([directory.Path])).InstalledFallback!;
        var cluster = "\u2605" + new string('\u0301', InstalledFontFallback.MaxCachedClusterLength);
        Assert.Null(fallback.Find(cluster.AsSpan(0, InstalledFontFallback.MaxCachedClusterLength), isEmoji: false, HanForms.Simplified, out var withFirst));
        Assert.Equal("Bbb Symbols", withFirst?.FamilyName);
        Assert.Equal(1, fallback.CachedClusterCount);
        Assert.Null(fallback.Find(cluster, isEmoji: false, HanForms.Simplified, out withFirst));
        Assert.Equal("Bbb Symbols", withFirst?.FamilyName);
        Assert.Equal(1, fallback.CachedClusterCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheInstalledFontFoundWhileAFileCannotBeReadIsLookedForAgain(bool isCoverageRead)
    {
        using var directory = new TemporaryFontDirectory();
        var preferred = directory.Write("preferred.ttf", CreateCoveringFont("Preferred Symbols", advance: 640, characters: [0x2605]));
        directory.Write("symbols.ttf", CreateCoveringFont("Bbb Symbols", advance: 640, characters: [0x2605]));
        var fonts = SystemFontCollection.Create([directory.Path]);
        var fallback = Create();
        var patient = Create();
        fallback.RetryDelay = 0;
        patient.RetryDelay = long.MaxValue / 2;
        if (isCoverageRead)
        {
            // The character map is known: only the loading of the font fails
            Assert.True(fonts.Match("Preferred Symbols", 400, isItalic: false)!.Covers(new Rune(0x2605)));
        }

        using (new FileStream(preferred, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Equal("Bbb Symbols", Find(fallback));
            Assert.Equal("Bbb Symbols", Find(patient));
        }

        Assert.Equal("Preferred Symbols", Find(fallback));
        Assert.Equal("Bbb Symbols", Find(patient));

        // The font is final once every file was read
        File.Delete(preferred);
        Assert.Equal("Preferred Symbols", Find(fallback));
        Assert.Equal(1, fallback.CachedClusterCount);

        InstalledFontFallback Create() => new FontStack(Boxes).WithInstalledFallback(fonts, new InstalledFontFallbackOptions { PreferredFamilies = ["Preferred Symbols"] }).InstalledFallback!;

        static string? Find(InstalledFontFallback fallback) => fallback.Find("\u2605", isEmoji: false, HanForms.Simplified, out _)?.FamilyName;
    }

    [Fact]
    public void ACharacterNoFontOfTheStackHasIsLookedForAmongTheInstalledFonts()
    {
        // An emoji, a Han ideograph and a symbol that the boxes font does not have. Each installed font draws its
        // characters with one glyph whose advance says which font was chosen.
        const int Emoji = 0x1F600;
        const int Han = 0x4E00;
        const int Star = 0x2605;
        using var directory = new TemporaryFontDirectory();
        directory.Write("everything.ttf", CreateCoveringFont("AAA Everything", advance: 320, characters: [Emoji, Han]));
        directory.Write("emoji.ttf", CreateCoveringFont("Noto Color Emoji", advance: 1280, characters: [Emoji]));
        directory.Write("cjk.ttf", CreateCoveringFont("Noto Sans CJK SC", advance: 768, characters: [Han]));
        directory.Write("light.ttf", CreateCoveringFont("Aaa Symbols", advance: 448, characters: [Star], weight: 300));
        var removedPath = directory.Write("removed.ttf", CreateCoveringFont("Abc Symbols", advance: 128, characters: [Star]));
        directory.Write("symbols.ttf", CreateCoveringFont("Bbb Symbols", advance: 640, characters: [Star]));
        directory.Write("symbols-bold.ttf", CreateCoveringFont("Bbb Symbols", advance: 896, characters: [Star], weight: 700));

        // A file whose character map is malformed (its number of subtables goes past the end of the table), and a file
        // removed after the scan, are skipped.
        directory.Write("broken.ttf", FontTestSupport.PatchTable(CreateCoveringFont("AAA Broken", advance: 64, characters: [Star]), "cmap", table => BinaryPrimitives.WriteUInt16BigEndian(table[2..], 0xFFFF)));
        var fonts = SystemFontCollection.Create([directory.Path]);
        File.Delete(removedPath);

        var stack = new FontStack(Boxes).WithInstalledFallback(fonts);
        Assert.True(stack.HasInstalledFallback);
        Assert.False(new FontStack(Boxes).HasInstalledFallback);
        Assert.Equal(new[] { Boxes }, stack.Fonts);
        var style = new TextStyle(stack, 16);

        // The ideograph is drawn with the font the platforms use for the script; the characters of the fonts are read
        // when they are needed, not when the fonts are scanned, and only from the fonts that are looked in.
        Assert.Equal(0, fonts.CoverageCache.ReadCount);
        var layout = TextLayout.Create("A\u4E00\u4E00", style);
        Assert.False(layout.HasMissingGlyphs);
        Assert.Equal(16 + 12 + 12, layout.Width);
        Assert.Equal(1, fonts.CoverageCache.ReadCount);

        // The emoji is drawn with the color emoji font of the platforms, the emoji in its text presentation with the
        // first family that has it.
        Assert.Equal(20, TextLayout.Create("\U0001F600", style).Width);
        Assert.Equal(5, TextLayout.Create("\U0001F600\uFE0E", style).Width);

        // The symbol is in no family of the platforms: the families whose face has the style of the primary font come
        // first, by name.
        layout = TextLayout.Create("\u2605A", style);
        Assert.False(layout.HasMissingGlyphs);
        Assert.Equal(10 + 16, layout.Width);
        var boldBoxes = FontSamples.Boxes();
        boldBoxes.WeightClass = 700;
        boldBoxes.IsBold = true;
        Assert.Equal(14, TextLayout.Create("\u2605", new TextStyle(new FontStack(FontTestSupport.Load(boldBoxes)).WithInstalledFallback(fonts), 16)).Width);
        var lightBoxes = FontSamples.Boxes();
        lightBoxes.WeightClass = 300;
        Assert.Equal(7, TextLayout.Create("\u2605", new TextStyle(new FontStack(FontTestSupport.Load(lightBoxes)).WithInstalledFallback(fonts), 16)).Width);
        Assert.False(fonts.Fonts.Single(font => font.FamilyName == "AAA Broken").Covers(new Rune(Star)));

        // The preferred families come first.
        var preferred = new FontStack(Boxes).WithInstalledFallback(fonts, new InstalledFontFallbackOptions { PreferredFamilies = ["AAA Everything"] });
        Assert.Equal(5, TextLayout.Create("\u4E00", new TextStyle(preferred, 16)).Width);

        // A character no installed font has is the missing glyph of the primary font.
        layout = TextLayout.Create("\U00010400", style);
        Assert.True(layout.HasMissingGlyphs);
        Assert.Equal(8, layout.Width);

        // Without fallback, the text is drawn with the fonts of the stack only.
        layout = TextLayout.Create("\u2605\u4E00", Style);
        Assert.True(layout.HasMissingGlyphs);
        Assert.Equal(16, layout.Width);
        Assert.Throws<ArgumentNullException>("value", () => new InstalledFontFallbackOptions { LoadOptions = null! });
        Assert.Throws<ArgumentNullException>("value", () => new InstalledFontFallbackOptions { PreferredFamilies = null! });
    }

    [Fact]
    public void TheInstalledFontsOfAHanIdeographAreChosenByTheLanguageOfTheText()
    {
        // The installed CJK fonts all have the ideograph one; the advance of its glyph says which one was chosen.
        const int Han = 0x4E00;
        using var directory = new TemporaryFontDirectory();
        directory.Write("sc.ttf", CreateCoveringFont("Noto Sans CJK SC", advance: 768, characters: [Han]));
        directory.Write("tc.ttf", CreateCoveringFont("Noto Sans CJK TC", advance: 640, characters: [Han]));
        directory.Write("hk.ttf", CreateCoveringFont("Noto Sans CJK HK", advance: 896, characters: [Han]));
        directory.Write("jp.ttf", CreateCoveringFont("Noto Sans CJK JP", advance: 512, characters: [Han, 0x3042]));
        directory.Write("kr.ttf", CreateCoveringFont("Noto Sans CJK KR", advance: 1024, characters: [Han]));
        var fonts = SystemFontCollection.Create([directory.Path]);

        // One stack, so one fallback and one cache, for every language: the font of a cluster is kept per language.
        var stack = new FontStack(Boxes).WithInstalledFallback(fonts);
        double Width(string text, string? language) => TextLayout.Create(text, new TextStyle(stack, 16) { Language = language }).Width;
        Assert.Equal(8, Width("\u4E00", "ja"));
        Assert.Equal(12, Width("\u4E00", null));
        Assert.Equal(8, Width("\u4E00", "ja-JP"));
        Assert.Equal(12, Width("\u4E00", "zh"));
        Assert.Equal(12, Width("\u4E00", "zh-Hans"));
        Assert.Equal(12, Width("\u4E00", "en"));
        Assert.Equal(10, Width("\u4E00", "zh-Hant"));
        Assert.Equal(10, Width("\u4E00", "zh-TW"));
        Assert.Equal(14, Width("\u4E00", "zh-HK"));
        Assert.Equal(14, Width("\u4E00", "yue"));
        Assert.Equal(16, Width("\u4E00", "ko"));
        Assert.Equal(16, Width("\u4E00", "ko-KR"));

        // The kana are Japanese whatever the language.
        Assert.Equal(8, Width("\u3042", "zh"));

        // The spans of a text have their own language.
        var text = new RichTextBuilder()
            .Append("\u4E00", new TextStyle(stack, 16) { Language = "ja" })
            .Append("\u4E00", new TextStyle(stack, 16) { Language = "zh-TW" })
            .Append("\u4E00", new TextStyle(stack, 16))
            .Build();
        Assert.Equal(8 + 10 + 12, TextLayout.Create(text).Width);

        // The preferred families still come first, whatever the language.
        var preferred = new FontStack(Boxes).WithInstalledFallback(fonts, new InstalledFontFallbackOptions { PreferredFamilies = ["Noto Sans CJK KR"] });
        Assert.Equal(16, TextLayout.Create("\u4E00", new TextStyle(preferred, 16) { Language = "ja" }).Width);

        // The fonts of the stack are used in their order, whatever the language.
        var stackFont = Font.Load(CreateCoveringFont("Stack CJK", advance: 320, characters: [Han]));
        Assert.Equal(5, TextLayout.Create("\u4E00", new TextStyle(new FontStack(Boxes, stackFont).WithInstalledFallback(fonts), 16) { Language = "ja" }).Width);

        // Without a font of the language, the ideograph is looked for in the fonts of Simplified Chinese.
        using var simplifiedOnly = new TemporaryFontDirectory();
        simplifiedOnly.Write("sc.ttf", CreateCoveringFont("Noto Sans CJK SC", advance: 768, characters: [Han]));
        var simplified = new FontStack(Boxes).WithInstalledFallback(SystemFontCollection.Create([simplifiedOnly.Path]));
        Assert.Equal(12, TextLayout.Create("\u4E00", new TextStyle(simplified, 16) { Language = "ja" }).Width);
        Assert.Equal(12, TextLayout.Create("\u4E00", new TextStyle(simplified, 16) { Language = "zh-HK" }).Width);
    }

    [Fact]
    public void TheOptionsShapeTheLinesOfTheLayout()
    {
        // The distance between tabulation stops, in spaces of 8 pixels.
        AssertRectangles(TextLayout.Create("\tB", Style, new TextLayoutOptions { TabSize = 4 }), new PointD(0, 0), B(32, 0));
        AssertRectangles(TextLayout.Create("B\tB", Style, new TextLayoutOptions { TabSize = 2 }), new PointD(0, 0), B(0, 0), B(16, 0));

        // The indent of the first line of each paragraph, which counts in the width that is left for it.
        var layout = TextLayout.Create("A A\nA", Style, new TextLayoutOptions { MaxWidth = 45, FirstLineIndent = 10 });
        Assert.Equal(3, layout.LineCount);
        Assert.Equal((10, 0, 10), (layout.Lines[0].X, layout.Lines[1].X, layout.Lines[2].X));
        Assert.Equal(26, layout.Width);
        AssertRectangles(layout, new PointD(0, 0), A(10, 0), A(0, 16), A(10, 32));

        // The height of the lines: what it adds to the height of the font is split above and below.
        layout = TextLayout.Create("A\nA", Style, new TextLayoutOptions { LineHeight = 32 });
        Assert.Equal(64, layout.Height);
        Assert.Equal(21, layout.Baseline);
        Assert.Equal(new TextLine(2, 1, 0, 32, 16, 32, 21, false), layout.Lines[1]);
        AssertRectangles(layout, new PointD(0, 0), A(0, 8), A(0, 40));
        layout = TextLayout.Create("A\nA", Style, new TextLayoutOptions { LineHeight = 12 });
        Assert.Equal(24, layout.Height);
        Assert.Equal(11, layout.Baseline);
    }

    [Fact]
    public void ANegativeFirstLineIndentIsAHangingIndent()
    {
        // The first line of each paragraph starts at the edge, and the lines after it are indented: the indent counts
        // in the width that is left for them, and every line is in the box of the layout.
        var layout = TextLayout.Create("A A A\nA", Style, new TextLayoutOptions { MaxWidth = 45, FirstLineIndent = -10 });
        Assert.Equal(3, layout.LineCount);
        Assert.Equal((0, 10, 0), (layout.Lines[0].X, layout.Lines[1].X, layout.Lines[2].X));
        Assert.Equal(40, layout.Width);
        AssertRectangles(layout, new PointD(0, 0), A(0, 0), A(24, 0), A(10, 16), A(0, 32));
        Assert.Equal(RectangleD.FromLTRB(2, 1, 40 - 2, 32 + 13), layout.InkBounds);
        Assert.Equal(new RectangleD(10, 16, 0, 16), layout.GetCaretRectangle(4));
        Assert.Equal(new TextHit(1, 4, 1, isTrailing: false, isInside: true), layout.HitTest(new PointD(11, 20)));
        Assert.Equal(new TextHit(1, 4, 1, isTrailing: false, isInside: false), layout.HitTest(new PointD(5, 20)));

        // Without a width to wrap at, a paragraph is one line, which the hanging indent leaves at the edge.
        layout = TextLayout.Create("A A\nA", Style, new TextLayoutOptions { FirstLineIndent = -10 });
        Assert.Equal((0, 0), (layout.Lines[0].X, layout.Lines[1].X));
        Assert.Equal(40, layout.Width);
        Assert.Equal(2, layout.InkBounds.Left);

        // The indent is on the side the paragraph starts from, and alignment places a line in the room it leaves.
        foreach (var (alignment, direction, expected) in ((TextAlignment, TextDirection, double[])[])
            [
                (TextAlignment.Start, TextDirection.LeftToRight, [0, 10, 0]),
                (TextAlignment.Center, TextDirection.LeftToRight, [2.5, 19.5, 14.5]),
                (TextAlignment.End, TextDirection.LeftToRight, [5, 29, 29]),
                (TextAlignment.Start, TextDirection.RightToLeft, [5, 19, 29]),
                (TextAlignment.Center, TextDirection.RightToLeft, [2.5, 9.5, 14.5]),
                (TextAlignment.End, TextDirection.RightToLeft, [0, 0, 0]),
            ])
        {
            layout = TextLayout.Create("A A A\nA", Style, new TextLayoutOptions { MaxWidth = 45, FirstLineIndent = -10, Alignment = alignment, Direction = direction });
            Assert.Equal(expected, layout.Lines.Select(line => line.X));
            Assert.All(layout.Lines, line => Assert.True(line.X >= 0 && line.X + line.Width <= 45));
        }

        // In a vertical layout, the lines after the first one are moved down.
        layout = TextLayout.Create("A A A\nA", Style, new TextLayoutOptions { WritingMode = TextWritingMode.VerticalRightToLeft, Orientation = TextOrientation.Sideways, MaxHeight = 45, FirstLineIndent = -10 });
        Assert.Equal((0, 10, 0), (layout.Lines[0].Y, layout.Lines[1].Y, layout.Lines[2].Y));
        Assert.Equal(40, layout.Height);
        Assert.True(layout.InkBounds.Top >= 0);
    }

    [Fact]
    public void TheNumberOfLinesIsLimitedByTheConfigurationOfTheFont()
    {
        var font = FontTestSupport.Load(FontSamples.Boxes(), new FontLoadOptions { Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxTextLines = 2 } } });
        var style = new TextStyle(font, 16);
        Assert.Equal(2, TextLayout.Create("A\nA", style).LineCount);
        var exception = Assert.Throws<ImageResourceLimitException>(() => TextLayout.Create("A\nA\nA", style));
        Assert.Equal(ImageResourceLimitKind.TextLines, exception.Kind);
        Assert.Equal(2, exception.Limit);
        Assert.Equal(3, exception.Requested);
        Assert.Throws<ImageResourceLimitException>(() => TextLayout.Create("A A A", style, new TextLayoutOptions { MaxWidth = 20 }));

        // A number of lines the caller asks for cuts the text instead.
        var layout = TextLayout.Create("A\nA\nA", style, new TextLayoutOptions { MaxLines = 2 });
        Assert.True(layout.IsTruncated);
        Assert.Equal(2, layout.LineCount);
    }

    [Fact]
    public void SettingsAreValidated()
    {
        Assert.Throws<ArgumentNullException>("fonts", () => new TextStyle(null!, 16));
        Assert.Throws<ArgumentOutOfRangeException>("size", () => new TextStyle(Boxes, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TextStyle(Boxes, 16) { LetterSpacing = double.NaN });
        Assert.Throws<ArgumentOutOfRangeException>(() => new TextStyle(Boxes, 16) { WordSpacing = 1e9 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new TextStyle(Boxes, 16) { Decorations = (TextDecorations)8 });
        Assert.Throws<ArgumentNullException>(() => new TextStyle(Boxes, 16) { Features = null! });
        Assert.Throws<ArgumentException>(() => new TextStyle(Boxes, 16) { Language = "" });
        Assert.Throws<ArgumentException>(() => new TextStyle(Boxes, 16) { Language = "en_US" });
        Assert.Throws<ArgumentException>(() => new TextStyle(Boxes, 16) { Language = "en-" });
        var style = new TextStyle(Boxes, 16);
        Assert.Null(style.Language);
        Assert.Null(new TextStyle(Boxes, 16) { Language = null }.Language);
        Assert.Empty(style.Features);
        Assert.Null(style.Brush);
        Assert.Equal(TextDecorations.None, style.Decorations);

        Assert.Throws<ArgumentOutOfRangeException>(() => new TextLayoutOptions { MaxWidth = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new TextLayoutOptions { MaxWidth = double.NaN });
        Assert.Throws<ArgumentOutOfRangeException>(() => new TextLayoutOptions { MaxHeight = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new TextLayoutOptions { MaxLines = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new TextLayoutOptions { TabSize = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new TextLayoutOptions { TabSize = 1025 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new TextLayoutOptions { LineHeight = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new TextLayoutOptions { FirstLineIndent = double.PositiveInfinity });
        Assert.Throws<ArgumentOutOfRangeException>(() => new TextLayoutOptions { Alignment = (TextAlignment)4 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new TextLayoutOptions { Direction = (TextDirection)3 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new TextLayoutOptions { WritingMode = (TextWritingMode)3 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new TextLayoutOptions { WritingMode = (TextWritingMode)(-1) });
        Assert.Throws<ArgumentOutOfRangeException>(() => new TextLayoutOptions { Orientation = (TextOrientation)3 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new TextLayoutOptions { Wrapping = (TextWrapping)2 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new TextLayoutOptions { WordBreak = (TextWordBreak)3 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new TextLayoutOptions { LineBreak = (TextLineBreak)3 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new TextLayoutOptions { OverflowWrap = (TextOverflowWrap)2 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new TextLayoutOptions { Hyphenation = (TextHyphenation)3 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new TextLayoutOptions { Trimming = (TextTrimming)3 });
        Assert.Throws<ArgumentException>(() => new TextLayoutOptions { Ellipsis = new string('.', 17) });
        Assert.Throws<ArgumentException>(() => new TextLayoutOptions { HyphenCharacter = new string('-', 17) });
        var options = TextLayoutOptions.Default;
        Assert.Equal((double.PositiveInfinity, double.PositiveInfinity, int.MaxValue, 8), (options.MaxWidth, options.MaxHeight, options.MaxLines, options.TabSize));
        Assert.Equal((TextWrapping.Wrap, TextAlignment.Start, TextDirection.Auto, TextHyphenation.Manual, TextTrimming.None), (options.Wrapping, options.Alignment, options.Direction, options.Hyphenation, options.Trimming));

        Assert.Throws<ArgumentNullException>("text", () => TextLayout.Create(null!, Style));
        Assert.Throws<ArgumentNullException>("style", () => TextLayout.Create("A", (TextStyle)null!));
        Assert.Throws<ArgumentNullException>("text", () => TextLayout.Create((RichText)null!));
        Assert.Throws<ArgumentException>("text", () => TextLayout.Create(new RichTextBuilder().Build()));
        Assert.Throws<ArgumentNullException>("text", () => new RichTextBuilder().Append(null!, Style));
        Assert.Throws<ArgumentNullException>("style", () => new RichTextBuilder().Append("A", null!));
        var builder = new RichTextBuilder().Append("A", Style);
        var first = builder.Build();
        builder.Clear();
        Assert.Empty(builder.Build().Spans);
        Assert.Equal("A", first.Text);
    }

    [Fact]
    public void ATextOfSeveralPaintsIsDrawnWithEachOfThem()
    {
        // Three paints, a gradient among them, with decorations: every pixel is what drawing each part alone gives.
        var gradient = new LinearGradientBrush(new PointD(0, 0), new PointD(60, 0), [new GradientStop(0, new Rgba32(255, 255, 0)), new GradientStop(1, new Rgba32(0, 255, 255))]);
        var text = new RichTextBuilder()
            .Append("AB", new TextStyle(Boxes, 16) { Brush = Red, Decorations = TextDecorations.Underline })
            .Append("C", new TextStyle(Boxes, 16) { Brush = gradient })
            .Append("A", new TextStyle(Boxes, 16) { Decorations = TextDecorations.Strikethrough, DecorationBrush = Blue })
            .Build();
        var layout = TextLayout.Create(text);

        var actual = Render(64, 20, canvas => canvas.FillText(White, layout, new PointD(1, 2)), PixelFormat.Rgba32);
        var expected = Render(
            64,
            20,
            canvas =>
            {
                canvas.FillRectangle(Red, new RectangleD(3, 3, 12, 12));
                canvas.FillRectangle(Red, new RectangleD(16, 7, 6, 8));
                canvas.FillRectangle(Red, new RectangleD(1, 17, 22, 1));
                canvas.FillRectangle(gradient, new RectangleD(23, 2, 12, 16));
                canvas.FillRectangle(White, new RectangleD(37, 3, 12, 12));
                canvas.FillRectangle(Blue, new RectangleD(35, 11, 16, 1));
            },
            PixelFormat.Rgba32);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void APointOfALayoutIsOnACharacterOfTheText()
    {
        // At 16 pixels, A is 16 pixels wide, B and the space 8, C 12. "AB C" then, on a second line, "A":
        // A from 0 to 16, B to 24, the space to 32, C to 44.
        var style = new TextStyle(Extended, 16);
        var layout = TextLayout.Create("AB C\nA", style);
        Assert.Equal(new TextHit(0, 0, 1, isTrailing: false, isInside: true), layout.HitTest(new PointD(1, 1)));
        Assert.Equal(new TextHit(0, 0, 1, isTrailing: true, isInside: true), layout.HitTest(new PointD(9, 5)));
        Assert.Equal(new TextHit(0, 1, 1, isTrailing: false, isInside: true), layout.HitTest(new PointD(17, 3)));
        Assert.Equal(new TextHit(0, 1, 1, isTrailing: true, isInside: true), layout.HitTest(new PointD(22, 15.9)));
        Assert.Equal(new TextHit(0, 2, 1, isTrailing: false, isInside: true), layout.HitTest(new PointD(27, 3)));
        Assert.Equal(new TextHit(0, 3, 1, isTrailing: true, isInside: true), layout.HitTest(new PointD(43, 3)));
        Assert.Equal(new TextHit(1, 5, 1, isTrailing: false, isInside: true), layout.HitTest(new PointD(5, 20)));

        // The middle of a character is its second half: a click there puts the caret after it
        Assert.False(layout.HitTest(new PointD(7.9, 3)).IsTrailing);
        Assert.True(layout.HitTest(new PointD(8, 3)).IsTrailing);
        Assert.Equal(0, layout.HitTest(new PointD(7.9, 3)).CaretIndex);
        Assert.Equal(1, layout.HitTest(new PointD(8, 3)).CaretIndex);
        Assert.Equal(4, layout.HitTest(new PointD(43, 3)).CaretIndex);

        // Beside, above or below the text: the nearest character, and the point is not on it
        Assert.Equal(new TextHit(0, 3, 1, isTrailing: true, isInside: false), layout.HitTest(new PointD(100, 3)));
        Assert.Equal(new TextHit(0, 0, 1, isTrailing: false, isInside: false), layout.HitTest(new PointD(-5, 3)));
        Assert.Equal(new TextHit(0, 1, 1, isTrailing: false, isInside: false), layout.HitTest(new PointD(17, -10)));
        Assert.Equal(new TextHit(1, 5, 1, isTrailing: true, isInside: false), layout.HitTest(new PointD(50, 20)));
        Assert.Equal(new TextHit(1, 5, 1, isTrailing: false, isInside: false), layout.HitTest(new PointD(5, 100)));
        Assert.Equal(6, layout.HitTest(new PointD(50, 100)).CaretIndex);
        Assert.Equal(new TextHit(1, 5, 1, isTrailing: false, isInside: false), layout.HitTest(new PointD(double.NegativeInfinity, double.PositiveInfinity)));
        Assert.Throws<ArgumentException>(() => layout.HitTest(new PointD(double.NaN, 0)));
        Assert.Throws<ArgumentException>(() => layout.HitTest(new PointD(0, double.NaN)));
        Assert.Equal("line 0, character 3+1, trailing, outside", layout.HitTest(new PointD(100, 3)).ToString());
        Assert.NotEqual(layout.HitTest(new PointD(1, 1)), layout.HitTest(new PointD(9, 5)));
        Assert.Equal(layout.HitTest(new PointD(1, 1)).GetHashCode(), layout.HitTest(new PointD(2, 2)).GetHashCode());

        // A letter and its mark are one character: the font draws them as one glyph, and a caret cannot go between them
        var accented = TextLayout.Create("A\u0301B", style);
        Assert.Equal(new TextHit(0, 0, 2, isTrailing: true, isInside: true), accented.HitTest(new PointD(12, 3)));
        Assert.Equal(2, accented.HitTest(new PointD(12, 3)).CaretIndex);
        Assert.Equal(new TextHit(0, 2, 1, isTrailing: false, isInside: true), accented.HitTest(new PointD(17, 3)));
        Assert.Equal(new RectangleD(0, 0, 0, 16), accented.GetCaretRectangle(1));
        Assert.Equal(new RectangleD(16, 0, 0, 16), accented.GetCaretRectangle(2));

        // The space that ends a wrapped line hangs beyond its width, and is still a character of that line; an
        // aligned line has its characters where they are drawn
        var wrapped = TextLayout.Create("AA AA", style, new TextLayoutOptions { MaxWidth = 40 });
        Assert.Equal(new TextHit(0, 2, 1, isTrailing: false, isInside: true), wrapped.HitTest(new PointD(35, 3)));
        Assert.Equal(new TextHit(1, 4, 1, isTrailing: true, isInside: true), wrapped.HitTest(new PointD(30, 17)));
        var centered = TextLayout.Create("AB", style, new TextLayoutOptions { MaxWidth = 100, Alignment = TextAlignment.Center });
        Assert.Equal(new TextHit(0, 1, 1, isTrailing: false, isInside: true), centered.HitTest(new PointD(55, 3)));
        Assert.Equal(new TextHit(0, 0, 1, isTrailing: false, isInside: false), centered.HitTest(new PointD(10, 3)));
        Assert.Equal(new RectangleD(54, 0, 0, 16), centered.GetCaretRectangle(1));

        // A line without character, and a text without character
        var blank = TextLayout.Create("A\n\nA", style);
        Assert.Equal(new TextHit(1, 2, 0, isTrailing: false, isInside: false), blank.HitTest(new PointD(5, 20)));
        Assert.Equal(2, blank.HitTest(new PointD(5, 20)).CaretIndex);
        Assert.Equal(new RectangleD(0, 16, 0, 16), blank.GetCaretRectangle(2));
        var empty = TextLayout.Create(string.Empty, style);
        Assert.Equal(new TextHit(0, 0, 0, isTrailing: false, isInside: false), empty.HitTest(new PointD(3, 3)));
        Assert.Equal(new RectangleD(0, 0, 0, 16), empty.GetCaretRectangle(0));
        Assert.Empty(empty.GetSelectionRectangles(0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => empty.GetCaretRectangle(1));
    }

    [Fact]
    public void ACaretAndASelectionAreWhereTheirCharactersAre()
    {
        var style = new TextStyle(Extended, 16);
        var layout = TextLayout.Create("AB C\nA", style);

        // Before each character; at a line break, after the last character of its line; then the second line
        Assert.Equal(
            [new RectangleD(0, 0, 0, 16), new RectangleD(16, 0, 0, 16), new RectangleD(24, 0, 0, 16), new RectangleD(32, 0, 0, 16), new RectangleD(44, 0, 0, 16), new RectangleD(0, 16, 0, 16), new RectangleD(16, 16, 0, 16)],
            Enumerable.Range(0, 7).Select(layout.GetCaretRectangle));
        Assert.Throws<ArgumentOutOfRangeException>(() => layout.GetCaretRectangle(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => layout.GetCaretRectangle(7));

        // A caret is where a click puts it
        foreach (var x in new[] { -3.0, 1, 9, 17, 23, 30, 43, 60 })
        {
            var hit = layout.HitTest(new PointD(x, 3));
            var caret = layout.GetCaretRectangle(hit.CaretIndex);
            Assert.InRange(caret.X, Math.Clamp(x, 0, 44) - 8, Math.Clamp(x, 0, 44) + 8);
        }

        // The characters of a range that follow each other on a line are one rectangle, as tall as the line
        Assert.Equal([new RectangleD(16, 0, 28, 16)], layout.GetSelectionRectangles(1, 3));
        Assert.Equal([new RectangleD(32, 0, 12, 16), new RectangleD(0, 16, 16, 16)], layout.GetSelectionRectangles(3, 3));
        Assert.Equal([new RectangleD(0, 0, 44, 16), new RectangleD(0, 16, 16, 16)], layout.GetSelectionRectangles(0, 6));
        Assert.Equal([new RectangleD(0, 16, 16, 16)], layout.GetSelectionRectangles(4, 2));
        Assert.Empty(layout.GetSelectionRectangles(4, 1));
        Assert.Empty(layout.GetSelectionRectangles(2, 0));
        Assert.Empty(layout.GetSelectionRectangles(6, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => layout.GetSelectionRectangles(-1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => layout.GetSelectionRectangles(0, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => layout.GetSelectionRectangles(5, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => layout.GetSelectionRectangles(7, 0));

        // A wrapped paragraph: the position between two lines is the start of the second one, and the space that
        // hangs at the end of a line is selected with it
        var wrapped = TextLayout.Create("AA AA", style, new TextLayoutOptions { MaxWidth = 40 });
        Assert.Equal(new RectangleD(32, 0, 0, 16), wrapped.GetCaretRectangle(2));
        Assert.Equal(new RectangleD(0, 16, 0, 16), wrapped.GetCaretRectangle(3));
        Assert.Equal([new RectangleD(16, 0, 24, 16), new RectangleD(0, 16, 16, 16)], wrapped.GetSelectionRectangles(1, 3));

        // Justified, the characters are where the wider spaces put them: the first line holds "A A", whose space is
        // stretched from 8 to 28 pixels to fill the 60, and the space that hangs after it
        var justified = TextLayout.Create("A A A A", style, new TextLayoutOptions { MaxWidth = 60, Alignment = TextAlignment.Justify });
        Assert.Equal(new TextLine(0, 4, 0, 0, 60, 16, 13, false), justified.Lines[0]);
        Assert.Equal(new RectangleD(44, 0, 0, 16), justified.GetCaretRectangle(2));
        Assert.Equal([new RectangleD(16, 0, 52, 16)], justified.GetSelectionRectangles(1, 3));
        Assert.Equal(new TextHit(0, 1, 1, isTrailing: false, isInside: true), justified.HitTest(new PointD(28, 3)));
        Assert.Equal(new TextHit(0, 1, 1, isTrailing: true, isInside: true), justified.HitTest(new PointD(31, 3)));
    }

    [Fact]
    public void TheCharactersOfRightToLeftTextStartOnTheirRight()
    {
        // Alef then bet, drawn as C (12 pixels) then A (16): bet is from 0 to 16 and alef from 16 to 28
        var style = new TextStyle(Extended, 16);
        var layout = TextLayout.Create("\u05D0\u05D1", style);
        Assert.Equal(new TextHit(0, 0, 1, isTrailing: false, isInside: true), layout.HitTest(new PointD(27, 3)));
        Assert.Equal(new TextHit(0, 0, 1, isTrailing: true, isInside: true), layout.HitTest(new PointD(17, 3)));
        Assert.Equal(new TextHit(0, 1, 1, isTrailing: false, isInside: true), layout.HitTest(new PointD(15, 3)));
        Assert.Equal(new TextHit(0, 1, 1, isTrailing: true, isInside: true), layout.HitTest(new PointD(1, 3)));
        Assert.Equal(new TextHit(0, 1, 1, isTrailing: true, isInside: false), layout.HitTest(new PointD(-4, 3)));
        Assert.Equal(new TextHit(0, 0, 1, isTrailing: false, isInside: false), layout.HitTest(new PointD(40, 3)));

        // The caret goes from the right to the left as it goes through the text
        Assert.Equal([28.0, 16, 0], Enumerable.Range(0, 3).Select(index => layout.GetCaretRectangle(index).X));
        Assert.Equal([new RectangleD(16, 0, 12, 16)], layout.GetSelectionRectangles(0, 1));
        Assert.Equal([new RectangleD(0, 0, 28, 16)], layout.GetSelectionRectangles(0, 2));

        // A line of a right-to-left paragraph that has no character starts on its right
        var aligned = TextLayout.Create("\u05D0\n", style, new TextLayoutOptions { MaxWidth = 40 });
        Assert.Equal(new RectangleD(40, 0, 0, 16), aligned.GetCaretRectangle(0));
        Assert.Equal(new RectangleD(28, 0, 0, 16), aligned.GetCaretRectangle(1));

        // Hebrew in a left-to-right paragraph: B from 0 to 8, bet to 24, alef to 36, B to 44. The text is B, alef,
        // bet, B: what follows in the text does not follow on the line, and a range can be two rectangles
        var mixed = TextLayout.Create("B\u05D0\u05D1B", style);
        Assert.Equal([0.0, 36, 24, 36, 44], Enumerable.Range(0, 5).Select(index => mixed.GetCaretRectangle(index).X));
        Assert.Equal([new RectangleD(0, 0, 8, 16), new RectangleD(24, 0, 12, 16)], mixed.GetSelectionRectangles(0, 2));
        Assert.Equal([new RectangleD(8, 0, 28, 16)], mixed.GetSelectionRectangles(1, 2));
        Assert.Equal([new RectangleD(8, 0, 16, 16), new RectangleD(36, 0, 8, 16)], mixed.GetSelectionRectangles(2, 2));
        Assert.Equal(new TextHit(0, 2, 1, isTrailing: true, isInside: true), mixed.HitTest(new PointD(9, 3)));
        Assert.Equal(new TextHit(0, 1, 1, isTrailing: false, isInside: true), mixed.HitTest(new PointD(35, 3)));
        Assert.Equal(new TextHit(0, 3, 1, isTrailing: false, isInside: true), mixed.HitTest(new PointD(37, 3)));

        // Lam and alef are drawn as one glyph, 8 pixels wide: each letter has half of it, lam on the right
        var ligature = TextLayout.Create("\u0644\u0627", new TextStyle(FontTestSupport.Load(FontSamples.ArabicForms()), 16));
        Assert.Equal(8, ligature.Width);
        Assert.Equal(new TextHit(0, 0, 1, isTrailing: false, isInside: true), ligature.HitTest(new PointD(7, 3)));
        Assert.Equal(new TextHit(0, 0, 1, isTrailing: true, isInside: true), ligature.HitTest(new PointD(5, 3)));
        Assert.Equal(new TextHit(0, 1, 1, isTrailing: false, isInside: true), ligature.HitTest(new PointD(3, 3)));
        Assert.Equal(new TextHit(0, 1, 1, isTrailing: true, isInside: true), ligature.HitTest(new PointD(1, 3)));
        Assert.Equal([8.0, 4, 0], Enumerable.Range(0, 3).Select(index => ligature.GetCaretRectangle(index).X));
        Assert.Equal([new RectangleD(4, 0, 4, 16)], ligature.GetSelectionRectangles(0, 1));
        Assert.Equal([new RectangleD(0, 0, 4, 16)], ligature.GetSelectionRectangles(1, 1));
    }

    [Fact]
    public void ALineOfManyRubiesPlacesEachAnnotationAboveItsBase()
    {
        // 30,000 rubies on one line: the base of each one is found in one pass over the glyphs of the line. Each base is
        // a one (16 pixels), its annotation two ones at 8 pixels per em, as long as the base.
        const int Count = 30_000;
        var style = new TextStyle(Ideographs, 16);
        var annotationStyle = new TextStyle(Ideographs, 8);
        var builder = new RichTextBuilder();
        for (var i = 0; i < Count; i++)
        {
            builder.AppendRuby("\u4E00", style, "\u4E00\u4E00", annotationStyle);
        }

        var layout = TextLayout.Create(builder.Build());
        Assert.Equal(1, layout.LineCount);
        Assert.Equal(Count * 16, layout.Width);
        var single = TextLayout.Create(new RichTextBuilder().AppendRuby("\u4E00", style, "\u4E00\u4E00", annotationStyle).Build());
        Assert.Equal(single.InkBounds.Top, layout.InkBounds.Top);
        Assert.Equal(single.InkBounds.Left, layout.InkBounds.Left);
        Assert.Equal(single.InkBounds.Right + ((Count - 1) * 16), layout.InkBounds.Right, 1e-6);
    }

    [Fact]
    public void TheAnnotationsOfRubiesCountTowardTheLimitsOfTheText()
    {
        // 30 rubies of one character, each with an annotation of 10: 330 characters of text, and 300 glyphs of annotations
        var builder = FontSamples.Boxes();
        builder.CharacterMap[0x4E00] = FontSamples.BoxA;
        Font Load(ImageResourceLimits limits) => FontTestSupport.Load(builder, new FontLoadOptions { Configuration = new ImageConfiguration { Limits = limits } });
        static RichText Rubies(Font font)
        {
            var style = new TextStyle(font, 16);
            var annotationStyle = new TextStyle(font, 8);
            var text = new RichTextBuilder();
            for (var i = 0; i < 30; i++)
            {
                text.AppendRuby("\u4E00", style, new string('\u4E00', 10), annotationStyle);
            }

            return text.Build();
        }

        Assert.Equal(ImageResourceLimitKind.TextLength, Assert.Throws<ImageResourceLimitException>(() => TextLayout.Create(Rubies(Load(new ImageResourceLimits { MaxTextLength = 329 })))).Kind);
        Assert.Equal(ImageResourceLimitKind.TextGlyphs, Assert.Throws<ImageResourceLimitException>(() => TextLayout.Create(Rubies(Load(new ImageResourceLimits { MaxTextGlyphs = 299 })))).Kind);
        Assert.Equal(1, TextLayout.Create(Rubies(Load(new ImageResourceLimits { MaxTextLength = 330, MaxTextGlyphs = 330 }))).LineCount);
    }

    [Fact]
    public void ARubyAnnotationIsCenteredAboveItsBase()
    {
        // The base, one (A, 16 pixels) and three (C, 12 pixels), is 28 pixels long; its annotation, four ones at 8
        // pixels per em, is 32 pixels long: the base gets 2 pixels before it and 2 after it.
        var style = new TextStyle(Ideographs, 16);
        var annotationStyle = new TextStyle(Ideographs, 8);
        var text = new RichTextBuilder().AppendRuby("\u4E00\u4E09", style, "\u4E00\u4E00\u4E00\u4E00", annotationStyle).Append("\u4E00", style).Build();
        Assert.Equal(2, text.Spans.Count);
        Assert.Equal("\u4E00\u4E00\u4E00\u4E00", text.Spans[0].RubyText);
        Assert.Same(annotationStyle, text.Spans[0].RubyStyle);
        Assert.Null(text.Spans[1].RubyText);
        Assert.Equal("\u4E00\u4E09\u4E00", text.Text);

        // The annotation, 8 pixels tall, stands on the ascent of the base (13 pixels): the baseline is 21 pixels down.
        // It starts at 0 and its ones are drawn from 1 to 31, from half a pixel down to its baseline at 6.5 pixels.
        var layout = TextLayout.Create(text);
        Assert.Equal(48, layout.Width);
        Assert.Equal(24, layout.Height);
        Assert.Equal(21, layout.Baseline);
        Assert.Equal(RectangleD.FromLTRB(1, 0.5, 46, 24), layout.InkBounds);
        Assert.Equal(18, layout.GetCaretRectangle(1).X);
        Assert.Equal(32, layout.GetCaretRectangle(2).X);

        // A line never ends inside the base
        var narrow = TextLayout.Create(text, new TextLayoutOptions { MaxWidth = 1 });
        Assert.Equal(2, narrow.LineCount);
        Assert.Equal((0, 2), (narrow.Lines[0].Start, narrow.Lines[0].Length));
        Assert.Equal(3, TextLayout.Create("\u4E00\u4E09\u4E00", style, new TextLayoutOptions { MaxWidth = 1 }).LineCount);
        Assert.Equal(2, TextLayout.Create(text, new TextLayoutOptions { MaxWidth = 1, OverflowWrap = TextOverflowWrap.Anywhere }).LineCount);

        // An empty annotation keeps the base whole, and adds nothing
        var bare = TextLayout.Create(new RichTextBuilder().AppendRuby("\u4E00\u4E09", style, "", annotationStyle).Build(), new TextLayoutOptions { MaxWidth = 1 });
        Assert.Equal(1, bare.LineCount);
        Assert.Equal(16, bare.Height);
        Assert.Throws<ArgumentException>(() => new RichTextBuilder().AppendRuby("", style, "\u4E00", annotationStyle));
    }

    [Theory]
    [InlineData(TextWritingMode.VerticalRightToLeft)]
    [InlineData(TextWritingMode.VerticalLeftToRight)]
    public void ARubyAnnotationIsOnTheRightOfItsBaseInAVerticalLine(TextWritingMode mode)
    {
        // The base, one and three, is 32 pixels long down the column, as its annotation of four ones at 8 pixels per em.
        // The column of the base is 16 pixels wide around its central baseline; the column of the annotation, 8 pixels
        // wide, is on its right.
        var style = new TextStyle(Ideographs, 16);
        var text = new RichTextBuilder().AppendRuby("\u4E00\u4E09", style, "\u4E00\u4E00\u4E00\u4E00", new TextStyle(Ideographs, 8)).Build();
        var layout = TextLayout.Create(text, Vertical(mode: mode));
        Assert.Equal(24, layout.Width);
        Assert.Equal(32, layout.Height);
        Assert.Equal(8, layout.Baseline);
        Assert.Equal(2, layout.InkBounds.Left);
        Assert.Equal(23, layout.InkBounds.Right);
        Assert.Equal(1, layout.InkBounds.Top);

        // The annotation is drawn: the right column has ink, from the first one to the last one.
        var samples = RenderLayout(layout);
        Assert.True(samples[(4 * 24) + 20] > 0);
        Assert.True(samples[(28 * 24) + 20] > 0);
        Assert.Equal(0, samples[(4 * 24) + 15]);
    }

    [Fact]
    public void ARubyIsHintedAndDrawnWithItsText()
    {
        var font = Font.Load(HintedFontPath("DroidSans"));
        var text = new RichTextBuilder().Append("The ", new TextStyle(font, 13)).AppendRuby("ruby", new TextStyle(font, 13), "annotation", new TextStyle(font, 7)).Build();
        foreach (var hinting in (TextHinting[])[TextHinting.None, TextHinting.Light, TextHinting.Full])
        {
            foreach (var mode in (TextWritingMode[])[TextWritingMode.Horizontal, TextWritingMode.VerticalRightToLeft])
            {
                var layout = TextLayout.Create(text, new TextLayoutOptions { Hinting = hinting, WritingMode = mode });
                var samples = RenderLayout(layout);
                Assert.Contains(samples, sample => sample > 0);

                // What is measured is what is drawn
                Assert.Equal(samples, RenderLayout(layout, path: true));
            }
        }
    }

    private static int[] RenderLayout(TextLayout layout, bool path = false)
    {
        using var image = new Image<Gray8>((int)Math.Ceiling(layout.Width), (int)Math.Ceiling(layout.Height), new Gray8(0));
        image.Draw(canvas =>
        {
            if (path)
            {
                canvas.Fill(White, layout.ToPath(new PointD(0, 0)));
            }
            else
            {
                canvas.FillText(White, layout, new PointD(0, 0));
            }
        }, Ct);
        return DrawingTestSupport.ReadSamples(image.Frames[0]);
    }

    [Fact]
    public void AVerticalLineSetsUprightCharactersOneUnderTheOther()
    {
        // The line is 16 pixels wide, the ascent and the descent of the font, and its baseline is in its middle.
        // Each ideograph advances by 16 pixels and is centered in them: there is no kerning between upright glyphs.
        var style = new TextStyle(Ideographs, 16);
        var layout = TextLayout.Create("\u4E00\u4E8C\u4E09", style, Vertical());
        Assert.Equal(16, layout.Width);
        Assert.Equal(48, layout.Height);
        Assert.Equal(8, layout.Baseline);
        Assert.Equal(new[] { new TextLine(0, 3, 0, 0, 16, 48, 8, false) }, layout.Lines);
        Assert.Equal(RectangleD.FromLTRB(2, 2, 14, 48), layout.InkBounds);
        AssertRectangles(layout, new PointD(3, 1), UprightA(0, 0), UprightB(0, 16), UprightC(0, 32));

        // The ideographic comma is upright too, and a line of one column is the same whatever side lines go to
        layout = TextLayout.Create("\u4E00\u3001", style, Vertical(mode: TextWritingMode.VerticalLeftToRight));
        Assert.Equal(new[] { new TextLine(0, 2, 0, 0, 16, 32, 8, false) }, layout.Lines);
        AssertRectangles(layout, new PointD(0, 0), UprightA(0, 0), (new RectangleD(5, 23, 6, 2), null));

        // The path of the text is what is drawn
        var path = TextLayout.Create("\u4E00\u4E8C", style, Vertical()).ToPath(new PointD(3, 1));
        Assert.Equal(
            Render(120, 70, canvas =>
            {
                canvas.FillRectangle(White, new RectangleD(5, 3, 12, 12));
                canvas.FillRectangle(White, new RectangleD(8, 21, 6, 8));
            }),
            Render(120, 70, canvas => canvas.Fill(White, path)));
    }

    [Fact]
    public void TheCharactersOfAVerticalLineAreUprightOrOnTheirSide()
    {
        // Latin letters are on their side: the line "AB" of a horizontal layout, with its kerning, turned a quarter
        // of a turn clockwise, its baseline 5 pixels on the left of the middle of the line
        var style = new TextStyle(Ideographs, 16);
        var layout = TextLayout.Create("AB", style, Vertical());
        Assert.Equal(16, layout.Width);
        Assert.Equal(22, layout.Height);
        Assert.Equal(RectangleD.FromLTRB(3, 2, 15, 21), layout.InkBounds);
        AssertRectangles(layout, new PointD(0, 0), SidewaysA(0, 0), SidewaysB(0, 14));

        // Both in one line: each one advances down the line
        layout = TextLayout.Create("\u4E00A\u4E8C", style, Vertical());
        Assert.Equal(48, layout.Height);
        AssertRectangles(layout, new PointD(2, 1), UprightA(0, 0), SidewaysA(0, 16), UprightB(0, 32));

        // A bracket is upright with the vertical form of its font: without one, it is on its side
        layout = TextLayout.Create("\u300C", style, Vertical());
        Assert.Equal(8, layout.Height);
        AssertRectangles(layout, new PointD(0, 0), SidewaysB(0, 0));

        // Every character upright, or every character on its side
        layout = TextLayout.Create("AB", style, Vertical(orientation: TextOrientation.Upright));
        Assert.Equal(32, layout.Height);
        AssertRectangles(layout, new PointD(0, 0), UprightA(0, 0), UprightB(0, 16));
        layout = TextLayout.Create("\u4E00\u4E8C", style, Vertical(orientation: TextOrientation.Sideways));
        Assert.Equal(22, layout.Height);
        AssertRectangles(layout, new PointD(0, 0), SidewaysA(0, 0), SidewaysB(0, 14));

        // Right-to-left text is on its side and reads from the bottom of the line; upright, it reads from the top
        layout = TextLayout.Create("\u05D0\u05D1", style, Vertical());
        AssertRectangles(layout, new PointD(0, 0), SidewaysA(0, 0), SidewaysC(0, 16));
        layout = TextLayout.Create("\u05D0\u05D1", style, Vertical(orientation: TextOrientation.Upright));
        AssertRectangles(layout, new PointD(0, 0), UprightC(0, 0), UprightA(0, 16));

        // The orientation is not used in a horizontal layout
        layout = TextLayout.Create("\u4E00\u4E8C", style, new TextLayoutOptions { Orientation = TextOrientation.Sideways });
        Assert.Equal(22, layout.Width);
        Assert.Equal(16, layout.Height);
        AssertRectangles(layout, new PointD(0, 0), A(0, 0), B(14, 0));
    }

    [Fact]
    public void VerticalLinesFollowEachOtherToTheLeftOrToTheRight()
    {
        // The first line is the rightmost one, and the baseline of the layout is the one of that line
        var style = new TextStyle(Ideographs, 16);
        var layout = TextLayout.Create("\u4E00\u4E8C\n\u4E09", style, Vertical());
        Assert.Equal(32, layout.Width);
        Assert.Equal(32, layout.Height);
        Assert.Equal(24, layout.Baseline);
        Assert.Equal(new[] { new TextLine(0, 3, 16, 0, 16, 32, 8, false), new TextLine(3, 1, 0, 0, 16, 16, 8, false) }, layout.Lines);
        AssertRectangles(layout, new PointD(1, 2), UprightA(16, 0), UprightB(16, 16), UprightC(0, 0));

        // Or the leftmost one
        layout = TextLayout.Create("\u4E00\u4E8C\n\u4E09", style, Vertical(mode: TextWritingMode.VerticalLeftToRight));
        Assert.Equal(32, layout.Width);
        Assert.Equal(8, layout.Baseline);
        Assert.Equal(new[] { new TextLine(0, 3, 0, 0, 16, 32, 8, false), new TextLine(3, 1, 16, 0, 16, 16, 8, false) }, layout.Lines);
        AssertRectangles(layout, new PointD(1, 2), UprightA(0, 0), UprightB(0, 16), UprightC(16, 0));

        // Lines are wrapped at the height of the layout: two ideographs and a space are 40 pixels. The space that ends
        // a wrapped line hangs.
        layout = TextLayout.Create("\u4E00\u4E00 \u4E00\u4E00 \u4E00\u4E00", style, Vertical(maxHeight: 40));
        Assert.Equal(3, layout.LineCount);
        Assert.Equal(48, layout.Width);
        Assert.Equal(32, layout.Height);
        Assert.Equal(new TextLine(0, 3, 32, 0, 16, 32, 8, false), layout.Lines[0]);
        Assert.Equal(new TextLine(6, 2, 0, 0, 16, 32, 8, false), layout.Lines[2]);
        AssertRectangles(layout, new PointD(0, 0), UprightA(32, 0), UprightA(32, 16), UprightA(16, 0), UprightA(16, 16), UprightA(0, 0), UprightA(0, 16));
        Assert.Equal(2, TextLayout.Create("\u4E00\u4E00 \u4E00\u4E00 \u4E00\u4E00", style, Vertical(maxHeight: 72)).LineCount);

        // And aligned in it, from their top
        layout = TextLayout.Create("\u4E00\u4E00\n\u4E00", style, Vertical(maxHeight: 40, alignment: TextAlignment.End));
        Assert.Equal(new[] { new TextLine(0, 3, 16, 8, 16, 32, 8, false), new TextLine(3, 1, 0, 24, 16, 16, 8, false) }, layout.Lines);
        AssertRectangles(layout, new PointD(0, 0), UprightA(16, 8), UprightA(16, 24), UprightA(0, 24));
        layout = TextLayout.Create("\u4E00", style, Vertical(maxHeight: 40, alignment: TextAlignment.Center));
        AssertRectangles(layout, new PointD(0, 0), UprightA(0, 12));

        // The width is the room the lines must fit: the text is cut after the last line that does
        layout = TextLayout.Create("\u4E00\n\u4E8C\n\u4E09", style, Vertical(maxWidth: 40));
        Assert.Equal(2, layout.LineCount);
        Assert.True(layout.IsTruncated);
        Assert.Equal(32, layout.Width);

        // A line that is not wrapped is trimmed at the height of the layout: the ellipsis is set as the text it ends
        var trimmed = new TextLayoutOptions { WritingMode = TextWritingMode.VerticalRightToLeft, MaxHeight = 40, Wrapping = TextWrapping.NoWrap, Trimming = TextTrimming.Character, Ellipsis = "\u3001" };
        layout = TextLayout.Create("\u4E00\u4E00\u4E00\u4E00", style, trimmed);
        Assert.True(layout.IsTruncated);
        Assert.Equal(32, layout.Height);
        AssertRectangles(layout, new PointD(0, 0), UprightA(0, 0), (new RectangleD(5, 23, 6, 2), null));

        // A text is scaled to fit a box: four ideographs are 16 by 64 pixels
        layout = TextLayout.CreateToFit("\u4E00\u4E00\u4E00\u4E00", style, 16, 32, Vertical());
        Assert.Equal(0.5, layout.Scale);
        Assert.Equal(8, layout.Width);
        Assert.Equal(32, layout.Height);
    }

    [Theory]
    [InlineData(TextWritingMode.VerticalRightToLeft)]
    [InlineData(TextWritingMode.VerticalLeftToRight)]
    public void AVerticalTextIsFittedInColumns(TextWritingMode mode)
    {
        // Twenty ideographs are one column 320 pixels long. In a 64 by 64 box, they fit in four columns of five
        // ideographs 12.8 pixels square: at a larger scale, a column holds four, and the five columns are too wide
        var style = new TextStyle(Ideographs, 16);
        var text = new string('\u4E00', 20);
        var layout = TextLayout.CreateToFit(text, style, 64, 64, Vertical(mode: mode));
        Assert.Equal(0.8, layout.Scale);
        Assert.False(layout.IsTruncated);
        Assert.Equal(51.2, layout.Width, 1e-9);
        Assert.Equal(64, layout.Height);
        Assert.True(layout.InkBounds.Right <= 64 && layout.InkBounds.Bottom <= 64);

        // The first column is on the side the lines start from
        Assert.Equal(4, layout.LineCount);
        for (var i = 0; i < 4; i++)
        {
            var line = layout.Lines[i];
            var column = mode == TextWritingMode.VerticalRightToLeft ? 3 - i : i;
            Assert.Equal((i * 5, 5, 0.0, 12.8, 64.0), (line.Start, line.Length, line.Y, line.Width, line.Height));
            Assert.Equal(column * 12.8, line.X, 1e-9);
        }

        // The text fits at its smallest scale
        Assert.Equal(0.8, TextLayout.CreateToFit(text, style, 64, 64, Vertical(mode: mode), minimumScale: 0.8).Scale);

        // Above it, the text is laid out at its smallest scale, its columns wrapped at the height of the box as when
        // it is fitted, and cut after the last column that fits
        var cut = TextLayout.CreateToFit(text, style, 64, 64, Vertical(mode: mode), minimumScale: 0.9);
        Assert.Equal(0.9, cut.Scale);
        Assert.True(cut.IsTruncated);
        Assert.Equal([4, 4, 4, 4], cut.Lines.Select(line => line.Length));
        Assert.True(cut.Width <= 64 && cut.Height <= 64);
    }

    [Fact]
    public void AVerticalLineOfTextOnItsSideIsAHorizontalLineTurned()
    {
        // Everything a line has is turned with it: its glyphs, its decorations, its background, its alignment, the
        // order of right-to-left text. The lines of the horizontal layout go down and those of the vertical layout
        // to the left: the vertical layout is the horizontal one turned a quarter of a turn clockwise.
        var decorated = new TextStyle(Ideographs, 16) { Decorations = TextDecorations.Underline | TextDecorations.Overline | TextDecorations.Strikethrough, Brush = Red, BackgroundBrush = Blue };
        var plain = new TextStyle(Ideographs, 16);
        var large = new TextStyle(Ideographs, 32) { Outline = new Pen(Blue, 2) };
        var text = new RichTextBuilder().Append("AB BA ", plain).Append("AC", decorated).Append(" \u05D0\u05D1 B\nA", plain).Append("B", large).AppendPlaceholder(10, 6, 4, plain).Append(" \u4E00\u4E8C", plain).Build();
        foreach (var (length, alignment, indent, lineHeight, direction, justification, strategy) in ((double, TextAlignment, double, double?, TextDirection, TextJustification, TextLineBreakStrategy)[])
            [
                (double.PositiveInfinity, TextAlignment.Start, 0, null, TextDirection.Auto, TextJustification.InterWord, TextLineBreakStrategy.Greedy),
                (60, TextAlignment.Start, 0, null, TextDirection.Auto, TextJustification.InterWord, TextLineBreakStrategy.Greedy),
                (80, TextAlignment.End, 0, null, TextDirection.Auto, TextJustification.InterWord, TextLineBreakStrategy.Greedy),
                (80, TextAlignment.Center, 8, null, TextDirection.Auto, TextJustification.InterWord, TextLineBreakStrategy.Greedy),
                (80, TextAlignment.Justify, 0, 40, TextDirection.Auto, TextJustification.InterWord, TextLineBreakStrategy.Greedy),
                (60, TextAlignment.Start, 0, null, TextDirection.RightToLeft, TextJustification.InterWord, TextLineBreakStrategy.Greedy),
                (80, TextAlignment.Justify, 0, null, TextDirection.Auto, TextJustification.InterCharacter, TextLineBreakStrategy.Optimal),
                (70, TextAlignment.Justify, 0, null, TextDirection.RightToLeft, TextJustification.Auto, TextLineBreakStrategy.Optimal),
            ])
        {
            var horizontal = TextLayout.Create(text, new TextLayoutOptions { MaxWidth = length, Alignment = alignment, FirstLineIndent = indent, LineHeight = lineHeight, Direction = direction, Justification = justification, LineBreakStrategy = strategy });
            var vertical = TextLayout.Create(text, new TextLayoutOptions
            {
                WritingMode = TextWritingMode.VerticalRightToLeft,
                Orientation = TextOrientation.Sideways,
                MaxHeight = length,
                Alignment = alignment,
                FirstLineIndent = indent,
                LineHeight = lineHeight,
                Direction = direction,
                Justification = justification,
                LineBreakStrategy = strategy,
            });
            Assert.Equal(horizontal.Height, vertical.Width);
            Assert.Equal(horizontal.Width, vertical.Height);
            Assert.Equal(horizontal.LineCount, vertical.LineCount);
            Assert.Equal(RectangleD.FromLTRB(horizontal.Height - horizontal.InkBounds.Bottom, horizontal.InkBounds.Left, horizontal.Height - horizontal.InkBounds.Top, horizontal.InkBounds.Right), vertical.InkBounds);
            for (var i = 0; i < horizontal.LineCount; i++)
            {
                var line = horizontal.Lines[i];
                Assert.Equal(new TextLine(line.Start, line.Length, horizontal.Height - line.Y - line.Height, line.X, line.Height, line.Width, vertical.Lines[i].Baseline, line.IsRightToLeft), vertical.Lines[i]);
            }

            Assert.Equal(
                horizontal.Placeholders.Select(rectangle => new RectangleD(horizontal.Height - rectangle.Bottom, rectangle.X, rectangle.Height, rectangle.Width)),
                vertical.Placeholders);

            const int Width = 200;
            const int Height = 180;
            var expected = TurnClockwise(Render(Width, Height, canvas => canvas.FillText(White, horizontal, new PointD(4, 6))), Width, Height);
            Assert.Contains(expected, sample => sample != 0);
            Assert.Equal(expected, Render(Height, Width, canvas => canvas.FillText(White, vertical, new PointD(Height - 6 - vertical.Width, 4))));

            // The positions of the text are turned too
            for (var index = 0; index <= text.Text.Length; index++)
            {
                var caret = horizontal.GetCaretRectangle(index);
                Assert.Equal(new RectangleD(horizontal.Height - caret.Bottom, caret.X, caret.Height, 0), vertical.GetCaretRectangle(index));
            }

            Assert.Equal(
                horizontal.GetSelectionRectangles(2, text.Text.Length - 4).Select(rectangle => new RectangleD(horizontal.Height - rectangle.Bottom, rectangle.X, rectangle.Height, rectangle.Width)),
                vertical.GetSelectionRectangles(2, text.Text.Length - 4));
            for (var y = -3.5; y < horizontal.Height + 4; y += 5)
            {
                for (var x = -3.5; x < horizontal.Width + 4; x += 5)
                {
                    Assert.Equal(horizontal.HitTest(new PointD(x, y)), vertical.HitTest(new PointD(horizontal.Height - y, x)));
                }
            }
        }
    }

    [Fact]
    public void ThePositionsOfAVerticalTextAreDownItsLines()
    {
        var style = new TextStyle(Ideographs, 16);
        var layout = TextLayout.Create("\u4E00\u4E8C\n\u4E09", style, Vertical());

        // The first line is the column from 16 to 32, and the second one the column from 0 to 16
        Assert.Equal(new TextHit(0, 0, 1, isTrailing: false, isInside: true), layout.HitTest(new PointD(31, 0)));
        Assert.Equal(new TextHit(0, 1, 1, isTrailing: false, isInside: true), layout.HitTest(new PointD(24, 20)));
        Assert.Equal(new TextHit(0, 1, 1, isTrailing: true, isInside: true), layout.HitTest(new PointD(16, 28)));
        Assert.Equal(new TextHit(1, 3, 1, isTrailing: false, isInside: true), layout.HitTest(new PointD(15.9, 4)));
        Assert.Equal(new TextHit(1, 3, 1, isTrailing: true, isInside: false), layout.HitTest(new PointD(8, 30)));
        Assert.Equal(new TextHit(0, 0, 1, isTrailing: false, isInside: false), layout.HitTest(new PointD(40, 4)));
        Assert.Equal(new TextHit(1, 3, 1, isTrailing: false, isInside: false), layout.HitTest(new PointD(-5, 4)));
        Assert.Equal(new TextHit(0, 0, 1, isTrailing: false, isInside: false), layout.HitTest(new PointD(24, -2)));

        // A caret lies across its line, and a selection covers its characters down the line
        Assert.Equal(new RectangleD(16, 0, 16, 0), layout.GetCaretRectangle(0));
        Assert.Equal(new RectangleD(16, 16, 16, 0), layout.GetCaretRectangle(1));
        Assert.Equal(new RectangleD(16, 32, 16, 0), layout.GetCaretRectangle(2));
        Assert.Equal(new RectangleD(0, 0, 16, 0), layout.GetCaretRectangle(3));
        Assert.Equal(new RectangleD(0, 16, 16, 0), layout.GetCaretRectangle(4));
        Assert.Equal([new RectangleD(16, 0, 16, 32)], layout.GetSelectionRectangles(0, 2));
        Assert.Equal([new RectangleD(16, 16, 16, 16), new RectangleD(0, 0, 16, 16)], layout.GetSelectionRectangles(1, 3));
        Assert.Empty(layout.GetSelectionRectangles(1, 0));

        // With lines that go to the right, the first line is the column from 0 to 16
        layout = TextLayout.Create("\u4E00\u4E8C\n\u4E09", style, Vertical(mode: TextWritingMode.VerticalLeftToRight));
        Assert.Equal(new TextHit(0, 1, 1, isTrailing: false, isInside: true), layout.HitTest(new PointD(8, 20)));
        Assert.Equal(new TextHit(1, 3, 1, isTrailing: false, isInside: true), layout.HitTest(new PointD(16, 4)));
        Assert.Equal(new TextHit(1, 3, 1, isTrailing: false, isInside: false), layout.HitTest(new PointD(40, 4)));
        Assert.Equal(new RectangleD(0, 16, 16, 0), layout.GetCaretRectangle(1));
        Assert.Equal(new RectangleD(16, 0, 16, 0), layout.GetCaretRectangle(3));
        Assert.Equal([new RectangleD(0, 16, 16, 16), new RectangleD(16, 0, 16, 16)], layout.GetSelectionRectangles(1, 3));
    }

    [Fact]
    public void AVerticalLineHasDecorationsBackgroundsAndPlaceholders()
    {
        // The underline is on the left of the line, where it is under the text that is on its side: 2 pixels after
        // the baseline of that text, which is 5 pixels on the left of the middle of the line. The strikethrough of
        // upright text is in the middle of the line. The background is the whole line.
        var layout = TextLayout.Create("\u4E8C", new TextStyle(Ideographs, 16) { Decorations = TextDecorations.Underline }, Vertical());
        AssertRectangles(layout, new PointD(4, 2), UprightB(0, 0), (new RectangleD(0, 0, 1, 16), null));
        layout = TextLayout.Create("\u4E8C", new TextStyle(Ideographs, 16) { Decorations = TextDecorations.Strikethrough }, Vertical());
        AssertRectangles(layout, new PointD(4, 2), UprightB(0, 0), (new RectangleD(7.5, 0, 1, 16), null));
        layout = TextLayout.Create("\u4E8C\u4E00", new TextStyle(Ideographs, 16) { BackgroundBrush = Blue, Brush = Red }, Vertical());
        AssertRectangles(layout, new PointD(4, 2), (new RectangleD(0, 0, 16, 32), Blue), (UprightB(0, 0).Rectangle, Red), (UprightA(0, 16).Rectangle, Red));

        // A placeholder takes its height down the line and is centered on it; a wide one widens its line
        var style = new TextStyle(Ideographs, 16);
        var text = new RichTextBuilder().Append("\u4E00", style).AppendPlaceholder(10, 6, 0, style).Append("\u4E8C", style).Build();
        layout = TextLayout.Create(text, Vertical());
        Assert.Equal(16, layout.Width);
        Assert.Equal(38, layout.Height);
        Assert.Equal([new RectangleD(3, 16, 10, 6)], layout.Placeholders);
        AssertRectangles(layout, new PointD(0, 0), UprightA(0, 0), UprightB(0, 22));
        text = new RichTextBuilder().Append("\u4E00", style).AppendPlaceholder(24, 6, 0, style).Build();
        layout = TextLayout.Create(text, Vertical());
        Assert.Equal(24, layout.Width);
        Assert.Equal(12, layout.Baseline);
        Assert.Equal([new RectangleD(0, 16, 24, 6)], layout.Placeholders);
        AssertRectangles(layout, new PointD(0, 0), UprightA(4, 0));
    }

    [Fact]
    public void AVerticalTextFollowsAPathFromItsTop()
    {
        // Down a vertical line, the text is the one drawn at a point: the path is the baseline of the first line,
        // in the middle of it, and the lines that follow are on its left
        var style = new TextStyle(Ideographs, 16) { Decorations = TextDecorations.Underline, BackgroundBrush = Blue };
        var down = new VectorPathBuilder().MoveTo(60, 5).LineTo(60, 70).Build();
        foreach (var orientation in (TextOrientation[])[TextOrientation.Mixed, TextOrientation.Upright, TextOrientation.Sideways])
        {
            var layout = TextLayout.Create("\u4E00A\u4E8C\n\u4E09B", style, Vertical(orientation: orientation));
            var expected = Render(120, 70, canvas => canvas.FillText(White, layout, new PointD(60 - layout.Baseline, 5)));
            Assert.Contains(expected, sample => sample != 0);
            Assert.Equal(expected, Render(120, 70, canvas => canvas.FillText(White, layout, down)));

            // Aligned at the end of the path, the text ends there
            var end = Render(120, 70, canvas => canvas.FillText(White, layout, new PointD(60 - layout.Baseline, 70 - layout.Height)));
            Assert.Equal(end, Render(120, 70, canvas => canvas.FillText(White, layout, down, new TextPathOptions { Alignment = TextPathAlignment.End })));
        }

        // Along a line that goes to the right, the text is turned with its line: a quarter of a turn counterclockwise
        var upright = TextLayout.Create("\u4E00\u4E8C", new TextStyle(Ideographs, 16), Vertical());
        var right = new VectorPathBuilder().MoveTo(10, 30).LineTo(110, 30).Build();
        Assert.Equal(
            Render(120, 70, canvas =>
            {
                canvas.FillRectangle(White, new RectangleD(12, 24, 12, 12));
                canvas.FillRectangle(White, new RectangleD(30, 27, 8, 6));
            }),
            Render(120, 70, canvas => canvas.FillText(White, upright, right)));
    }

    [Fact]
    public void AFontSetsItsVerticalFormsAndItsVerticalMetrics()
    {
        // In this font, the brackets, the comma, the full stop and the long vowel mark have vertical forms: they
        // are upright, as the ideographs are, and its Latin letters are on their side
        var font = Font.Load(FixtureRoot.GetDirectory() / "fonts" / "noto-sans-cjk" / "NotoSansCJKjp-Regular.subset.otf");
        var style = new TextStyle(font, 16);
        const string Japanese = "\u300C\u65E5\u672C\u300D\u3001\u30FC\u3002";
        var mixed = RenderVertical(TextLayout.Create(Japanese, style, Vertical()));
        Assert.Contains(mixed, sample => sample != 0);
        Assert.Equal(RenderVertical(TextLayout.Create(Japanese, style, Vertical(orientation: TextOrientation.Upright))), mixed);
        Assert.NotEqual(RenderVertical(TextLayout.Create(Japanese, style, Vertical(orientation: TextOrientation.Sideways))), mixed);

        // On their side, the Latin letters have the middle of the ideographic em box of the font (BASE: 380 units
        // above the baseline) on the central baseline, not the middle of its ascent and its descent (436 units): they
        // are 0.896 pixels on the right of where a line whose text is all on its side has them
        var mixedLayout = TextLayout.Create("ABC", style, Vertical());
        var sideways = TextLayout.Create("ABC", style, Vertical(orientation: TextOrientation.Sideways));
        Assert.Equal(sideways.Width, mixedLayout.Width, 1e-9);
        Assert.Equal(sideways.InkBounds.X + 0.896, mixedLayout.InkBounds.X, 1e-9);
        Assert.Equal(sideways.InkBounds.Width, mixedLayout.InkBounds.Width, 1e-9);
        Assert.Equal(sideways.InkBounds.Y, mixedLayout.InkBounds.Y, 1e-9);
        Assert.Equal(sideways.InkBounds.Height, mixedLayout.InkBounds.Height, 1e-9);
        Assert.NotEqual(RenderVertical(TextLayout.Create("ABC", style, Vertical(orientation: TextOrientation.Upright))), RenderVertical(mixedLayout));

        // The vertical forms are a feature of the font, which a style can turn off: the glyphs of a horizontal line
        // are then set upright
        var withoutForms = TextLayout.Create(Japanese, new TextStyle(font, 16) { Features = [new FontFeature("vert", 0)] }, Vertical(orientation: TextOrientation.Upright));
        Assert.NotEqual(RenderVertical(TextLayout.Create(Japanese, style, Vertical(orientation: TextOrientation.Upright))), RenderVertical(withoutForms));

        // The rotated forms of this font are its vertical forms: it has no rotated glyph for the Latin letters
        var rotated = new TextStyle(font, 16) { Features = [new FontFeature("vrt2")] };
        Assert.Equal(RenderVertical(TextLayout.Create(Japanese, style, Vertical())), RenderVertical(TextLayout.Create(Japanese, rotated, Vertical())));
        Assert.Equal(RenderVertical(mixedLayout), RenderVertical(TextLayout.Create("ABC", rotated, Vertical())));

        // Two digits set in the room of one character take the forms of the font that are half an em wide (hwid);
        // three are narrowed, since the font has no forms a third of an em wide
        var combined = new TextStyle(font, 16) { IsCombinedUpright = true };
        Assert.Equal(1, GetWidthScale(TextLayout.Create("12", combined, Vertical())));
        Assert.Equal(1000.0 / 1665, GetWidthScale(TextLayout.Create("123", combined, Vertical())), 1e-9);

        // Every glyph advances by one em, the advance height of the font, and the line is as wide as its line height
        var layout = TextLayout.Create(Japanese, style, Vertical());
        var horizontal = TextLayout.Create(Japanese, style);
        Assert.Equal(7 * 16, layout.Height);
        Assert.Equal(horizontal.Height, layout.Width);
        Assert.Equal(horizontal.Height / 2, layout.Baseline);
        Assert.False(layout.HasMissingGlyphs);

        static int[] RenderVertical(TextLayout layout) => Render(60, 140, canvas => canvas.FillText(White, layout, new PointD(10, 5)));

        static double GetWidthScale(TextLayout layout)
        {
            Assert.Equal(1, layout.RunCount);
            layout.GetRun(0, out _, out _, out _, out _, out _, out var isSideways, out var widthScale);
            Assert.False(isSideways);
            return widthScale;
        }
    }

    [Fact]
    public void ABaselineTablePlacesTheTextOnItsSideInAVerticalLine()
    {
        // The ideographic em box of the font is from -128 to 896 units: its middle, 6 pixels above the baseline, is
        // on the central baseline of the line, where the middle of the ascent and the descent, 5 pixels above it, is
        // without the table. The text on its side is 1 pixel further to the left, and so is the underline.
        var font = CreateIdeographs(builder => builder.RawTables["BASE"] = BuildBaseTable(("ideo", -128), ("idtp", 896)));
        var style = new TextStyle(font, 16);
        var layout = TextLayout.Create("AB", style, Vertical());
        Assert.Equal(16, layout.Width);
        AssertRectangles(layout, new PointD(0, 0), SidewaysA(-1, 0), SidewaysB(-1, 14));
        layout = TextLayout.Create("\u4E00A", style, Vertical());
        AssertRectangles(layout, new PointD(2, 1), UprightA(0, 0), SidewaysA(-1, 16));
        layout = TextLayout.Create("\u4E8C", new TextStyle(font, 16) { Decorations = TextDecorations.Underline }, Vertical());
        AssertRectangles(layout, new PointD(4, 2), UprightB(0, 0), (new RectangleD(-1, 0, 1, 16), null));

        // The top of the box is one em above its bottom when the table only gives the bottom
        font = CreateIdeographs(builder => builder.RawTables["BASE"] = BuildBaseTable(("ideo", -128)));
        AssertRectangles(TextLayout.Create("AB", new TextStyle(font, 16), Vertical()), new PointD(0, 0), SidewaysA(-1, 0), SidewaysB(-1, 14));

        // A horizontal line, and a vertical line whose text is all on its side, have the baseline of their text
        Assert.Equal(13, TextLayout.Create("AB", new TextStyle(font, 16)).Baseline);
        AssertRectangles(TextLayout.Create("AB", new TextStyle(font, 16), Vertical(orientation: TextOrientation.Sideways)), new PointD(0, 0), SidewaysA(0, 0), SidewaysB(0, 14));
    }

    [Fact]
    public void AVerticalLineAppliesTheFeaturesOfItsOrientation()
    {
        // The glyphs on their side have the forms their font has for that (vrtr): B in the place of A
        var font = CreateIdeographs(builder => builder.RawTables["GSUB"] = FontTestSupport.BuildSingleSubstitutions(("vrtr", FontSamples.BoxA, FontSamples.BoxB)));
        AssertRectangles(TextLayout.Create("A", new TextStyle(font, 16), Vertical()), new PointD(0, 0), SidewaysB(0, 0));
        AssertRectangles(TextLayout.Create("A", new TextStyle(font, 16), Vertical(orientation: TextOrientation.Upright)), new PointD(0, 0), UprightA(0, 0));
        AssertRectangles(TextLayout.Create("A", new TextStyle(font, 16)), new PointD(0, 0), A(0, 0));
        AssertRectangles(TextLayout.Create("A", new TextStyle(font, 16) { Features = [new FontFeature("vrtr", 0)] }, Vertical()), new PointD(0, 0), SidewaysA(0, 0));

        // A feature of one direction is applied as its counterpart where the glyphs go the other way: the
        // horizontal kana alternates of the style are the vertical ones of the font for upright text
        font = CreateIdeographs(builder => builder.RawTables["GSUB"] = FontTestSupport.BuildSingleSubstitutions(("vkna", FontSamples.BoxA, FontSamples.BoxC)));
        var style = new TextStyle(font, 16) { Features = [new FontFeature("hkna")] };
        AssertRectangles(TextLayout.Create("\u4E00", style, Vertical()), new PointD(0, 0), UprightC(0, 0));
        AssertRectangles(TextLayout.Create("\u4E00", style), new PointD(0, 0), A(0, 0));
        AssertRectangles(TextLayout.Create("\u4E00", new TextStyle(font, 16), Vertical()), new PointD(0, 0), UprightA(0, 0));

        // With the rotated forms of the font (vrt2), a character the font has a rotated glyph for is upright with
        // that glyph, the frame E as C here; the vertical forms are not applied, and the other characters are turned
        font = CreateIdeographs(builder => builder.RawTables["GSUB"] = FontTestSupport.BuildSingleSubstitutions(("vert", FontSamples.BoxA, FontSamples.BoxB), ("vrt2", 6, FontSamples.BoxC)));
        style = new TextStyle(font, 16) { Features = [new FontFeature("vrt2")] };
        var layout = TextLayout.Create("E\u4E00B", style, Vertical());
        Assert.Equal(40, layout.Height);
        AssertRectangles(layout, new PointD(0, 0), UprightC(0, 0), UprightA(0, 16), SidewaysB(0, 32));
        layout = TextLayout.Create("E\u4E00", new TextStyle(font, 16), Vertical());
        Assert.Equal(32, layout.Height);
        AssertRectangles(layout, new PointD(0, 0), (new RectangleD(3, 0, 12, 2), null), (new RectangleD(3, 14, 12, 2), null), (new RectangleD(3, 0, 2, 16), null), (new RectangleD(13, 0, 2, 16), null), UprightB(0, 16));
    }

    [Fact]
    public void ATextIsSetHorizontallyInTheRoomOfOneUprightCharacter()
    {
        // B and B are 16 pixels wide, one em: across the line, centered on it, and down the line in the middle of
        // the em, with the middle of the font (5 pixels above the baseline) there. The unit advances by one em.
        var style = new TextStyle(Ideographs, 16);
        var combined = new TextStyle(Ideographs, 16) { IsCombinedUpright = true };
        var text = new RichTextBuilder().Append("\u4E00", style).Append("BB", combined).Append("\u4E00", style).Build();
        var layout = TextLayout.Create(text, Vertical());
        Assert.Equal(16, layout.Width);
        Assert.Equal(48, layout.Height);
        AssertRectangles(layout, new PointD(0, 0), UprightA(0, 0), CombinedB(0, 16), CombinedB(8, 16), UprightA(0, 32));

        // It is one cluster down the line, whose characters share the em
        Assert.Equal(new RectangleD(0, 16, 16, 0), layout.GetCaretRectangle(1));
        Assert.Equal(new RectangleD(0, 24, 16, 0), layout.GetCaretRectangle(2));
        Assert.Equal(new RectangleD(0, 32, 16, 0), layout.GetCaretRectangle(3));
        Assert.Equal([new RectangleD(0, 16, 16, 16)], layout.GetSelectionRectangles(1, 2));

        // A wider text is narrowed to one em: A and A, 32 pixels, are drawn at half their width
        layout = TextLayout.Create("AA", combined, Vertical());
        Assert.Equal(16, layout.Height);
        Assert.Equal(RectangleD.FromLTRB(1, 1, 15, 13), layout.InkBounds);
        AssertRectangles(layout, new PointD(0, 0), (new RectangleD(1, 1, 6, 12), null), (new RectangleD(9, 1, 6, 12), null));
        var down = new VectorPathBuilder().MoveTo(60, 5).LineTo(60, 70).Build();
        Assert.Equal(
            Render(120, 70, canvas => canvas.FillText(White, layout, new PointD(60 - layout.Baseline, 5))),
            Render(120, 70, canvas => canvas.FillText(White, layout, down)));

        // Unless its font has forms half an em wide for two characters (hwid): B in the place of A
        var withWidths = new TextStyle(CreateIdeographs(builder => builder.RawTables["GSUB"] = FontTestSupport.BuildSingleSubstitutions(("hwid", FontSamples.BoxA, FontSamples.BoxB))), 16) { IsCombinedUpright = true };
        AssertRectangles(TextLayout.Create("AA", withWidths, Vertical()), new PointD(0, 0), CombinedB(0, 0), CombinedB(8, 0));

        // A line never ends inside it: B, a space and B are 24 pixels on their side, but one unit of 16 pixels
        var spaced = new RichTextBuilder().Append("\u4E00", style).Append("B B", combined).Append("\u4E00", style).Build();
        layout = TextLayout.Create(spaced, Vertical(maxHeight: 20));
        Assert.Equal(3, layout.LineCount);
        Assert.Equal(new TextLine(1, 3, 16, 0, 16, 16, 8, false), layout.Lines[1]);
        layout = TextLayout.Create(spaced, new TextLayoutOptions { WritingMode = TextWritingMode.VerticalRightToLeft, MaxHeight = 10, OverflowWrap = TextOverflowWrap.Anywhere });
        Assert.Equal(3, layout.LineCount);

        // Nothing changes in a horizontal line, or in a vertical line whose text is all on its side
        Assert.Equal(16, TextLayout.Create("BB", combined).Width);
        Assert.Equal(16, TextLayout.Create("BB", combined, Vertical(orientation: TextOrientation.Sideways)).Height);
        Assert.Equal(8, TextLayout.Create("B", combined, Vertical(orientation: TextOrientation.Sideways)).Height);
        Assert.Equal(16, TextLayout.Create("B", combined, Vertical()).Height);
    }

    [Fact]
    public void ShortRunsOfDigitsAreSetInTheRoomOfOneUprightCharacter()
    {
        // The digits are drawn as B. Two digits are one unit, three are on their side, each one 8 pixels down the line.
        var font = CreateIdeographs(builder =>
        {
            builder.CharacterMap['1'] = FontSamples.BoxB;
            builder.CharacterMap['2'] = FontSamples.BoxB;
            builder.CharacterMap['3'] = FontSamples.BoxB;
        });
        var style = new TextStyle(font, 16);
        var digits = new TextLayoutOptions { WritingMode = TextWritingMode.VerticalRightToLeft, CombineUprightDigits = 2 };
        var layout = TextLayout.Create("\u4E0012\u4E00", style, digits);
        Assert.Equal(48, layout.Height);
        AssertRectangles(layout, new PointD(0, 0), UprightA(0, 0), CombinedB(0, 16), CombinedB(8, 16), UprightA(0, 32));
        Assert.Equal(56, TextLayout.Create("\u4E00123\u4E00", style, digits).Height);
        Assert.Equal(48, TextLayout.Create("\u4E00123\u4E00", style, new TextLayoutOptions { WritingMode = TextWritingMode.VerticalRightToLeft, CombineUprightDigits = 3 }).Height);
        Assert.Equal(48, TextLayout.Create("\u4E001\u4E00", style, digits).Height);
        Assert.Equal(40, TextLayout.Create("\u4E001\u4E00", style, Vertical()).Height);

        // A run of digits that continues in another span is not combined
        var split = new RichTextBuilder().Append("1", style).Append("2", new TextStyle(font, 16) { Brush = Red }).Build();
        Assert.Equal(16, TextLayout.Create(split, digits).Height);
        Assert.Equal(32, TextLayout.Create(new RichTextBuilder().Append("1", style).Append("\u4E00", style).Build(), digits).Height);

        Assert.Throws<ArgumentOutOfRangeException>(() => new TextLayoutOptions { CombineUprightDigits = 1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new TextLayoutOptions { CombineUprightDigits = 5 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new TextLayoutOptions { CombineUprightDigits = -1 });
    }

    /// <summary>The glyph B of a text set in the room of one upright character, from the left of the line and from where the unit starts down the line.</summary>
    private static (RectangleD Rectangle, Brush? Brush) CombinedB(double x, double y) => (new RectangleD(x + 1, y + 5, 6, 8), null);

    /// <summary>Builds a BASE table whose horizontal axis gives baselines to the default script.</summary>
    private static byte[] BuildBaseTable(params (string Tag, int Coordinate)[] baselines)
    {
        var table = new List<byte>();
        var count = baselines.Length;
        UInt16(table, 1);
        UInt16(table, 0);
        UInt16(table, 8);
        UInt16(table, 0);

        // The axis: its baselines, sorted by tag, then its one script, whose values are in their order
        UInt16(table, 4);
        UInt16(table, 4 + 2 + (4 * count));
        UInt16(table, count);
        foreach (var (tag, _) in baselines)
        {
            Tag(table, tag);
        }

        UInt16(table, 1);
        Tag(table, "DFLT");
        UInt16(table, 8);
        UInt16(table, 6);
        UInt16(table, 0);
        UInt16(table, 0);
        UInt16(table, 0);
        UInt16(table, count);
        for (var i = 0; i < count; i++)
        {
            UInt16(table, 4 + (2 * count) + (4 * i));
        }

        foreach (var (_, coordinate) in baselines)
        {
            UInt16(table, 1);
            UInt16(table, coordinate);
        }

        return [.. table];
    }

    private static void UInt16(List<byte> table, int value)
    {
        table.Add((byte)(value >> 8));
        table.Add((byte)value);
    }

    private static void Tag(List<byte> table, string tag)
    {
        foreach (var character in tag)
        {
            table.Add((byte)character);
        }
    }

    private static byte[] CreateCoveringFont(string family, int advance, int[] characters, int weight = 400)
    {
        var builder = new FontBuilder { CmapFormats = FontCmapFormats.Format12, UnitsPerEm = 1024, Ascender = 832, Descender = -192, FamilyName = family, PostScriptName = null, WeightClass = weight, IsBold = weight >= 700 };
        builder.SubfamilyName = weight >= 700 ? "Bold" : "Regular";
        builder.AddGlyph(FontGlyph.Rectangle(256, 0, 0, 128, 128));
        builder.AddGlyph(FontGlyph.Rectangle(advance, 0, 0, advance, 512));
        foreach (var character in characters)
        {
            builder.CharacterMap[character] = 1;
        }

        return builder.Build();
    }

    private static (RectangleD Rectangle, Brush? Brush) A(double x, double y) => (new RectangleD(x + 2, y + 1, 12, 12), null);

    private static (RectangleD Rectangle, Brush? Brush) B(double x, double y) => (new RectangleD(x + 1, y + 5, 6, 8), null);

    private static (RectangleD Rectangle, Brush? Brush) C(double x, double y) => (new RectangleD(x, y, 12, 16), null);

    private static (RectangleD Rectangle, Brush? Brush) Hyphen(double x, double y) => (new RectangleD(x + 1, y + 8, 6, 2), null);

    private static TextLayoutOptions Vertical(
        TextWritingMode mode = TextWritingMode.VerticalRightToLeft,
        TextOrientation orientation = TextOrientation.Mixed,
        double maxHeight = double.PositiveInfinity,
        double maxWidth = double.PositiveInfinity,
        TextAlignment alignment = TextAlignment.Start)
        => new() { WritingMode = mode, Orientation = orientation, MaxHeight = maxHeight, MaxWidth = maxWidth, Alignment = alignment };

    /// <summary>The glyph A upright in a vertical line, from the left of the line and from where the pen is down the line.</summary>
    private static (RectangleD Rectangle, Brush? Brush) UprightA(double x, double y) => (new RectangleD(x + 2, y + 2, 12, 12), null);

    private static (RectangleD Rectangle, Brush? Brush) UprightB(double x, double y) => (new RectangleD(x + 5, y + 4, 6, 8), null);

    private static (RectangleD Rectangle, Brush? Brush) UprightC(double x, double y) => (new RectangleD(x + 2, y, 12, 16), null);

    /// <summary>The glyph A on its side in a vertical line, from the left of the line and from where the pen is down the line.</summary>
    private static (RectangleD Rectangle, Brush? Brush) SidewaysA(double x, double y) => (new RectangleD(x + 3, y + 2, 12, 12), null);

    private static (RectangleD Rectangle, Brush? Brush) SidewaysB(double x, double y) => (new RectangleD(x + 3, y + 1, 8, 6), null);

    private static (RectangleD Rectangle, Brush? Brush) SidewaysC(double x, double y) => (new RectangleD(x, y, 16, 12), null);

    /// <summary>Turns the samples of an image a quarter of a turn clockwise: the pixel (x, y) becomes the pixel (height - 1 - y, x).</summary>
    private static int[] TurnClockwise(int[] samples, int width, int height)
    {
        var channels = samples.Length / (width * height);
        var result = new int[samples.Length];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                samples.AsSpan(((y * width) + x) * channels, channels).CopyTo(result.AsSpan(((x * height) + (height - 1 - y)) * channels, channels));
            }
        }

        return result;
    }

    /// <summary>
    /// Asserts that a layout paints exactly the given rectangles of whole pixels, each with its brush or, without one,
    /// with the brush of the call. The arguments are the position of the pen and of the top of the line for the letters.
    /// </summary>
    private static void AssertRectangles(TextLayout layout, PointD origin, params (RectangleD Rectangle, Brush? Brush)[] rectangles)
    {
        var expected = Render(120, 70, canvas =>
        {
            foreach (var (rectangle, brush) in rectangles)
            {
                canvas.FillRectangle(brush ?? White, new RectangleD(origin.X + rectangle.X, origin.Y + rectangle.Y, rectangle.Width, rectangle.Height));
            }
        });
        Assert.Equal(expected, Render(120, 70, canvas => canvas.FillText(White, layout, origin)));
    }

    private static int[] Render(int width, int height, DrawingAction action, PixelFormat format = PixelFormat.Rgb24)
    {
        using var image = DrawingTestSupport.Create(format, width, height);
        image.Draw(action, Ct);
        return DrawingTestSupport.ReadSamples(image.Frames[0]);
    }
    [Fact]
    public void ALongParagraphIsBrokenLineAfterLine()
    {
        // 600 words of 22 pixels (A is 16 pixels wide, B is 8, and the pair is kerned by 2), with spaces of 8 pixels:
        // five words and the four spaces between them are 142 pixels wide. After each line, only the start of the
        // text that follows is shaped again, far enough for the next line: every line is the same, to the last one.
        var text = string.Concat(Enumerable.Repeat("AB ", 599)) + "AB";
        var layout = TextLayout.Create(text, new TextStyle(Boxes, 16), new TextLayoutOptions { MaxWidth = 142 });

        Assert.HasCount(120, layout.Lines);
        for (var i = 0; i < layout.Lines.Count; i++)
        {
            Assert.Equal(i * 15, layout.Lines[i].Start);
            Assert.Equal(i == 119 ? 14 : 15, layout.Lines[i].Length);
            Assert.Equal(142, layout.Lines[i].Width);
        }

        // One pixel less, and a line has four words.
        layout = TextLayout.Create(text, new TextStyle(Boxes, 16), new TextLayoutOptions { MaxWidth = 141 });
        Assert.HasCount(150, layout.Lines);
        Assert.Equal(112, layout.Lines[149].Width);
        Assert.Equal(149 * 12, layout.Lines[149].Start);
    }

    [Fact]
    public void ALineThatEndsWithManySpacesIsCutOnceItsSpacesAreKnown()
    {
        // The first line is "AB" (22 pixels: 16 and 8, kerned by 2) and 200 spaces that hang; the part of the text the
        // line is cut from is long enough for the start of the next part to be measured before it is shaped again.
        var text = "AB" + new string(' ', 200) + "AB AB";
        var layout = TextLayout.Create(text, new TextStyle(Boxes, 16), new TextLayoutOptions { MaxWidth = 1000 });
        Assert.Equal(
            new[] { new TextLine(0, 202, 0, 0, 22, 16, 13, false), new TextLine(202, 5, 0, 16, 52, 16, 13, false) },
            layout.Lines);
    }
}
