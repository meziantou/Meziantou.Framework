using System.Xml;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Imaging.VectorGraphics;
using Meziantou.Framework.SnapshotTesting;
using Meziantou.Framework.VectorGraphics;
using Meziantou.Xunit;

namespace Meziantou.Framework.Tests;

public class AvatarGeneratorTests
{
    [Fact]
    public void ReadmeExample_CreateSvg()
    {
        #region AvatarGenerator_CreateSvg
        var svg = AvatarGenerator.CreateSvg("John Doe");
        Assert.StartsWith("<svg ", svg);
        Assert.Contains("aria-label=\"JD\"", svg);
        #endregion

        AssertDocumentationImage("JohnDoe", svg);
    }

    [Fact]
    public void ReadmeExample_CustomOptions()
    {
        #region AvatarGenerator_CustomOptions
        var options = new AvatarOptions
        {
            Bigram = "JD", // optional explicit 1-2 grapheme bigram
            Shape = AvatarShape.Round, // Round, Square, or RoundedSquare
            Size = 128,
        };
        options.Palette.Clear();
        options.Palette.Add(new AvatarColorPair("#CFDADE", "#153037")); // background, then foreground

        var svg = AvatarGenerator.CreateSvg("John Doe", options);
        Assert.Contains("width=\"128\" height=\"128\"", svg);
        Assert.Contains("<circle cx=\"64\" cy=\"64\" r=\"64\" fill=\"#CFDADE\"/>", svg);
        #endregion

        AssertDocumentationImage("CustomPalette", svg);
    }

    [Fact]
    public void Documentation_Shapes()
    {
        #region AvatarGenerator_Shapes
        var round = AvatarGenerator.CreateSvg("Ada Lovelace", new AvatarOptions { Shape = AvatarShape.Round });
        var square = AvatarGenerator.CreateSvg("Ada Lovelace", new AvatarOptions { Shape = AvatarShape.Square });
        var roundedSquare = AvatarGenerator.CreateSvg("Ada Lovelace", new AvatarOptions { Shape = AvatarShape.RoundedSquare });

        Assert.Contains("<circle ", round);
        Assert.Contains("<rect width=\"64\" height=\"64\" fill=", square);
        Assert.Contains(" rx=\"", roundedSquare);
        #endregion

        AssertDocumentationImage("Round", round);
        AssertDocumentationImage("Square", square);
        AssertDocumentationImage("RoundedSquare", roundedSquare);
    }

    [Fact]
    public void Documentation_Initials()
    {
        #region AvatarGenerator_Initials
        var threeWords = AvatarGenerator.CreateSvg("John Michael Doe"); // first and last words
        var compound = AvatarGenerator.CreateSvg("Jean-Pierre");       // connectors split the words
        var apostrophe = AvatarGenerator.CreateSvg("O'Brien");
        var singleWord = AvatarGenerator.CreateSvg("John");            // first two graphemes
        var japanese = AvatarGenerator.CreateSvg("山田太郎");
        var company = AvatarGenerator.CreateSvg("John Doe (Acme)");   // punctuation is skipped

        Assert.Contains(">JD</text>", threeWords);
        Assert.Contains(">JP</text>", compound);
        Assert.Contains(">OB</text>", apostrophe);
        Assert.Contains(">Jo</text>", singleWord);
        Assert.Contains(">山田</text>", japanese);
        Assert.Contains(">JA</text>", company);
        #endregion

        AssertDocumentationImage("InitialsJohnMichaelDoe", threeWords);
        AssertDocumentationImage("InitialsJeanPierre", compound);
        AssertDocumentationImage("InitialsOBrien", apostrophe);
        AssertDocumentationImage("InitialsJohn", singleWord);
        AssertDocumentationImage("InitialsYamadaTaro", japanese);
        AssertDocumentationImage("InitialsJohnDoeAcme", company);
    }

    [Fact]
    public void Documentation_ExplicitBigram()
    {
        #region AvatarGenerator_ExplicitBigram
        // The text comes from Bigram, the color still comes from the name
        var svg = AvatarGenerator.CreateSvg("Ada Lovelace", new AvatarOptions { Bigram = "A" });
        var fromName = AvatarGenerator.CreateSvg("Ada Lovelace");

        Assert.Contains(">A</text>", svg);
        Assert.Equal(GetBackground(fromName), GetBackground(svg));

        static string GetBackground(string svg) => svg.Split("fill=\"")[1].Split('"')[0];
        #endregion

        AssertDocumentationImage("ExplicitBigram", svg);
    }

    [Fact]
    public void Documentation_Accessibility()
    {
        #region AvatarGenerator_Accessibility
        // By default, the avatar is an image whose label is the bigram
        var byDefault = AvatarGenerator.CreateSvg("Ada Lovelace");
        Assert.Contains("role=\"img\" aria-label=\"AL\"", byDefault);

        // Announce the full name instead
        var labeled = AvatarGenerator.CreateSvg("Ada Lovelace", new AvatarOptions { AccessibleLabel = "Ada Lovelace" });
        Assert.Contains("role=\"img\" aria-label=\"Ada Lovelace\"", labeled);

        // Or hide it when the name is already displayed next to it
        var decorative = AvatarGenerator.CreateSvg("Ada Lovelace", new AvatarOptions { IsDecorative = true });
        Assert.Contains("aria-hidden=\"true\"", decorative);
        Assert.DoesNotContain("aria-label", decorative);
        #endregion
    }

    [Fact]
    public void Documentation_Determinism()
    {
        #region AvatarGenerator_Determinism
        // The same name always gives the same avatar; surrounding whitespace is ignored
        Assert.Equal(AvatarGenerator.CreateSvg("Ada Lovelace"), AvatarGenerator.CreateSvg("  Ada Lovelace "));

        // The color depends on the palette: adding or removing an entry changes the color of most names
        var options = new AvatarOptions();
        options.Palette.RemoveAt(options.Palette.Count - 1);
        Assert.NotEqual(AvatarGenerator.CreateSvg("Ada Lovelace"), AvatarGenerator.CreateSvg("Ada Lovelace", options));
        #endregion
    }

    [Fact]
    public void Documentation_UntrustedName()
    {
        #region AvatarGenerator_UntrustedName
        // A display name typed by a user, with markup and a control character
        var name = "<Ada> & \u0007Lovelace";
        var svg = AvatarGenerator.CreateSvg(name, new AvatarOptions { AccessibleLabel = name });

        // The result is always well-formed XML: the markup is escaped and the control character is removed
        var document = new XmlDocument();
        document.LoadXml(svg);
        Assert.Equal("<Ada> & Lovelace", document.DocumentElement!.GetAttribute("aria-label"));
        #endregion
    }

    [Fact]
    public void ReadmeExample_CreatePng()
    {
        #region AvatarGenerator_CreatePng
        // Lay the avatar out with the fonts that draw the image, so the initials are centered
        var measurer = SceneImageRenderer.CreateMeasurer();
        var scene = AvatarGenerator.CreateScene("John Doe", new AvatarOptions { Size = 128 }, measurer);

        using var image = scene.ToImage();
        Assert.Equal((128, 128), (image.Width, image.Height));

        // Save to a file (image.Save("avatar.png")) or to a stream, in any format
        using var png = new MemoryStream();
        image.Save(png, new PngEncoder());
        #endregion

        AssertDocumentationPng("JohnDoe", image);
    }

    [Fact]
    public void Documentation_CreateScene()
    {
        #region AvatarGenerator_CreateScene
        // The scene holds the shape and the initials: add elements, or write it as SVG
        var scene = AvatarGenerator.CreateScene("Ada Lovelace", new AvatarOptions { Shape = AvatarShape.RoundedSquare });
        var initials = scene.Root.Children.OfType<SceneText>().Single();
        Assert.Equal("AL", initials.Text);

        var svg = SvgSceneRenderer.Render(scene);
        Assert.StartsWith("<svg ", svg);
        #endregion
    }

    [Fact]
    public void CreateSvg_ExtractBigramFromMultiWordName()
    {
        var svg = AvatarGenerator.CreateSvg("John Doe", new AvatarOptions());

        Snapshot.Validate(svg, SnapshotType.Svg);
    }

    [Fact]
    public void CreateSvg_UsesDefaultOptionsWhenNoneProvided()
    {
        Assert.Equal(AvatarGenerator.CreateSvg("John Doe", new AvatarOptions()), AvatarGenerator.CreateSvg("John Doe"));
    }

    [Fact]
    public void CreateSvg_ExtractBigramFromThreeWordName()
    {
        var svg = AvatarGenerator.CreateSvg("John Michael Doe", new AvatarOptions());

        Snapshot.Validate(svg, SnapshotType.Svg);
    }

    [Fact]
    public void CreateSvg_ExtractBigramFromTwoLetterWord()
    {
        var svg = AvatarGenerator.CreateSvg("JD", new AvatarOptions());

        Snapshot.Validate(svg, SnapshotType.Svg);
    }

    [Fact]
    public void CreateSvg_ExtractBigramFromSingleWord()
    {
        var svg = AvatarGenerator.CreateSvg("John", new AvatarOptions());

        Snapshot.Validate(svg, SnapshotType.Svg);
    }

    [Fact]
    public void CreateSvg_ExtractBigramFromSingleCharacter()
    {
        var svg = AvatarGenerator.CreateSvg("J", new AvatarOptions());

        Snapshot.Validate(svg, SnapshotType.Svg);
    }

    [Fact]
    public void CreateSvg_UsesExplicitBigram()
    {
        var options = new AvatarOptions
        {
            Bigram = "aB",
        };

        var svg = AvatarGenerator.CreateSvg("John Doe", options);

        Snapshot.Validate(svg, SnapshotType.Svg);
    }

    [Fact]
    public void CreateSvg_ExtractBigram_UsesUnicodeComposedCharacter()
    {
        var svg = AvatarGenerator.CreateSvg("Éric Doe", new AvatarOptions());

        Assert.Equal("ÉD", GetRenderedBigram(svg));
    }

    [Fact]
    public void CreateSvg_ExtractBigram_UsesUnicodeDecomposedCharacterAsSingleTextElement()
    {
        var svg = AvatarGenerator.CreateSvg("E\u0301ric Doe", new AvatarOptions());
        var bigram = GetRenderedBigram(svg);

        Assert.Equal("E\u0301D", bigram);
        Assert.Equal(2, new StringInfo(bigram).LengthInTextElements);
    }

    [Fact]
    public void CreateSvg_ExtractBigram_HandlesGraphemeCluster()
    {
        var svg = AvatarGenerator.CreateSvg("👩🏽‍💻 Smith", new AvatarOptions());
        var bigram = GetRenderedBigram(svg);

        Assert.Equal("👩🏽‍💻S", bigram);
        Assert.Equal(2, new StringInfo(bigram).LengthInTextElements);
    }

    [Fact]
    public void CreateSvg_UsesExplicitBigram_GraphemeCluster()
    {
        var options = new AvatarOptions
        {
            Bigram = "👨‍👩‍👧‍👦",
        };

        var svg = AvatarGenerator.CreateSvg("John Doe", options);
        var bigram = GetRenderedBigram(svg);

        Assert.Equal("👨‍👩‍👧‍👦", bigram);
        Assert.Equal(1, new StringInfo(bigram).LengthInTextElements);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("abc")]
    [InlineData("abC")]
    [InlineData("a b")]
    public void CreateSvg_ThrowsWhenExplicitBigramIsInvalid(string bigram)
    {
        var options = new AvatarOptions
        {
            Bigram = bigram,
        };

        Assert.Throws<ArgumentException>(() => AvatarGenerator.CreateSvg("John Doe", options));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void CreateSvg_ThrowsWhenNameIsInvalid(string? name)
    {
        Assert.ThrowsAny<ArgumentException>(() => AvatarGenerator.CreateSvg(name!, new AvatarOptions()));
    }

    [Fact]
    public void CreateSvg_UsesNameForPaletteSelectionWhenBigramProvided()
    {
        var optionsWithFirstBigram = new AvatarOptions
        {
            Bigram = "XY",
        };
        optionsWithFirstBigram.Palette.Clear();
        optionsWithFirstBigram.Palette.Add(new AvatarColorPair("#010101", "#fefefe"));
        optionsWithFirstBigram.Palette.Add(new AvatarColorPair("#020202", "#ededed"));
        optionsWithFirstBigram.Palette.Add(new AvatarColorPair("#030303", "#dcdcdc"));

        var optionsWithSecondBigram = new AvatarOptions
        {
            Bigram = "AB",
        };
        optionsWithSecondBigram.Palette.Clear();
        optionsWithSecondBigram.Palette.Add(new AvatarColorPair("#010101", "#fefefe"));
        optionsWithSecondBigram.Palette.Add(new AvatarColorPair("#020202", "#ededed"));
        optionsWithSecondBigram.Palette.Add(new AvatarColorPair("#030303", "#dcdcdc"));

        var name = "John Michael Doe";
        var svg1 = AvatarGenerator.CreateSvg(name, optionsWithFirstBigram);
        var svg2 = AvatarGenerator.CreateSvg(name, optionsWithSecondBigram);

        Assert.Equal(GetBackgroundFill(svg1), GetBackgroundFill(svg2));
    }

    [Fact]
    public void CreateSvg_RendersRoundShape()
    {
        var options = new AvatarOptions();
        options.Shape = AvatarShape.Round;

        var svg = AvatarGenerator.CreateSvg("John Doe", options);

        Assert.Contains("<circle cx=\"32\" cy=\"32\" r=\"32\" fill=\"#cfdade\"/>", svg);
        Assert.DoesNotContain("<rect", svg);
    }

    [Fact]
    public void CreateSvg_RendersSquareShape()
    {
        var options = new AvatarOptions();
        options.Shape = AvatarShape.Square;

        var svg = AvatarGenerator.CreateSvg("John Doe", options);

        Snapshot.Validate(svg, SnapshotType.Svg);
    }

    [Fact]
    public void CreateSvg_RendersRoundedSquareShape()
    {
        var options = new AvatarOptions();
        options.Shape = AvatarShape.RoundedSquare;

        var svg = AvatarGenerator.CreateSvg("John Doe", options);

        Snapshot.Validate(svg, SnapshotType.Svg);
    }

    [Fact]
    public void CreateSvg_UsesDefaultSize()
    {
        var svg = AvatarGenerator.CreateSvg("John Doe", new AvatarOptions());

        Assert.Contains("width=\"64\" height=\"64\" viewBox=\"0 0 64 64\"", svg);
        Assert.Contains("font-size=\"32\"", svg);
    }

    [Fact]
    public void CreateSvg_UsesConfiguredSize()
    {
        var options = new AvatarOptions();
        options.Size = 128;

        var svg = AvatarGenerator.CreateSvg("John Doe", options);

        Snapshot.Validate(svg, SnapshotType.Svg);
    }

    [Fact]
    public void CreateSvg_UsesFractionalGeometryForOddSize()
    {
        var options = new AvatarOptions();
        options.Size = 65;

        var svg = AvatarGenerator.CreateSvg("John Doe", options);

        Assert.Contains("width=\"65\" height=\"65\" viewBox=\"0 0 65 65\"", svg);
        Assert.Contains("cx=\"32.5\" cy=\"32.5\" r=\"32.5\"", svg);
        Assert.Contains("font-size=\"32.5\"", svg);
    }

    [Fact]
    public void CreateSvg_UsesFractionalCornerRadiusForOddSize()
    {
        var options = new AvatarOptions();
        options.Size = 65;
        options.Shape = AvatarShape.RoundedSquare;

        var svg = AvatarGenerator.CreateSvg("John Doe", options);

        Assert.Contains("rx=\"16.25\" ry=\"16.25\"", svg);
    }

    [Fact]
    public void AvatarOptions_DefaultPaletteHasGoodContrast()
    {
        var options = new AvatarOptions();
        foreach (var pair in options.Palette)
        {
            var contrastRatio = GetContrastRatio(pair.BackgroundColor, pair.ForegroundColor);
            Assert.True(contrastRatio >= 4.5, $"Expected at least 4.5 contrast ratio for {pair.BackgroundColor}/{pair.ForegroundColor}, but got {contrastRatio:0.00}.");
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void CreateSvg_ThrowsWhenSizeIsInvalid(int size)
    {
        var options = new AvatarOptions
        {
            Size = size,
        };

        Assert.Throws<ArgumentOutOfRangeException>(() => AvatarGenerator.CreateSvg("John Doe", options));
    }

    [Fact]
    public void CreateSvg_ThrowsWhenOptionsIsNull()
    {
        Assert.Throws<ArgumentNullException>(() => AvatarGenerator.CreateSvg("John Doe", options: null!));
    }

    [Fact]
    public void CreateSvg_ThrowsWhenPaletteIsEmpty()
    {
        var options = new AvatarOptions();
        options.Palette.Clear();

        var exception = Assert.Throws<ArgumentException>(() => AvatarGenerator.CreateSvg("John Doe", options));
        Assert.Equal("options", exception.ParamName);
    }

    [Fact]
    public void CreateSvg_ThrowsWhenShapeIsNotSupported()
    {
        var options = new AvatarOptions
        {
            Shape = (AvatarShape)42,
        };

        var exception = Assert.Throws<ArgumentOutOfRangeException>(() => AvatarGenerator.CreateSvg("John Doe", options));
        Assert.Equal("options", exception.ParamName);
    }

    [Fact]
    public void CreateSvg_ThrowsWhenPaletteEntryHasNoColor()
    {
        var options = new AvatarOptions();
        options.Palette.Clear();
        options.Palette.Add(default);

        var exception = Assert.Throws<ArgumentException>(() => AvatarGenerator.CreateSvg("John Doe", options));
        Assert.Equal("options", exception.ParamName);
    }

    [Fact]
    public void CreateSvg_ReportsInvalidBigramOnTheOptionsParameter()
    {
        var options = new AvatarOptions
        {
            Bigram = "abc",
        };

        var exception = Assert.Throws<ArgumentException>(() => AvatarGenerator.CreateSvg("John Doe", options));
        Assert.Equal("options", exception.ParamName);
    }

    [Fact]
    public void CreateSvg_EscapesMarkupInTheNameDerivedBigram()
    {
        var svg = AvatarGenerator.CreateSvg("<& Doe", new AvatarOptions());

        Assert.Contains("aria-label=\"&lt;D\"", svg);
        Assert.Contains(">&lt;D</text>", svg);
    }

    [Fact]
    public void CreateSvg_EscapesMarkupInTheExplicitBigram()
    {
        var options = new AvatarOptions
        {
            Bigram = "<\"",
        };

        var svg = AvatarGenerator.CreateSvg("John Doe", options);

        Assert.Contains("aria-label=\"&lt;&quot;\"", svg);
        Assert.Contains(">&lt;&quot;</text>", svg);
    }

    [Fact]
    public void CreateSvg_EscapesMarkupInPaletteColors()
    {
        var options = new AvatarOptions();
        options.Palette.Clear();
        options.Palette.Add(new AvatarColorPair("red\"/><script>x</script><x y=\"", "#fff"));

        var svg = AvatarGenerator.CreateSvg("John Doe", options);

        Assert.Contains("fill=\"red&quot;/&gt;&lt;script&gt;x&lt;/script&gt;&lt;x y=&quot;\"", svg);
        Assert.DoesNotContain("<script>", svg);
    }

    [Theory]
    [InlineData("John Doe")]
    [InlineData("<& Doe")]
    [InlineData("\u0007Bob Smith")]
    [InlineData("\u0001\u0002")]
    [InlineData("\uFFFEA Doe")]
    [InlineData("\U0001F469\U0001F3FD‍\U0001F4BB Smith")]
    public void CreateSvg_ProducesWellFormedXml(string name)
    {
        var svg = AvatarGenerator.CreateSvg(name, new AvatarOptions());

        var document = new XmlDocument();
        document.LoadXml(svg);
    }

    [Theory]
    [InlineData("\u0007Bob Smith", "BS")]
    [InlineData("\u0000\u0000Bob Smith", "BS")]
    [InlineData("\uFFFEAlice Smith", "AS")]
    public void CreateSvg_RemovesCharactersThatAreInvalidInXmlFromTheName(string name, string expectedBigram)
    {
        var svg = AvatarGenerator.CreateSvg(name, new AvatarOptions());

        Assert.Equal(expectedBigram, GetRenderedBigram(svg));
    }

    [Fact]
    public void CreateSvg_RemovesAnUnpairedSurrogateFromTheName()
    {
        // A name truncated by char count splits an emoji and leaves a lone surrogate.
        var svg = AvatarGenerator.CreateSvg("Bob \ud83d", new AvatarOptions());

        Assert.Equal("Bo", GetRenderedBigram(svg));

        var document = new XmlDocument();
        document.LoadXml(svg);
    }

    [Fact]
    public void CreateSvg_ThrowsWhenExplicitBigramContainsAnUnpairedSurrogate()
    {
        var options = new AvatarOptions
        {
            Bigram = "\ud800",
        };

        var exception = Assert.Throws<ArgumentException>(() => AvatarGenerator.CreateSvg("John Doe", options));
        Assert.Equal("options", exception.ParamName);
    }

    [Theory]
    [InlineData("\u0001")]
    [InlineData("A\u0001")]
    [InlineData("\uFFFE")]
    public void CreateSvg_ThrowsWhenExplicitBigramContainsCharactersInvalidInXml(string bigram)
    {
        var options = new AvatarOptions
        {
            Bigram = bigram,
        };

        var exception = Assert.Throws<ArgumentException>(() => AvatarGenerator.CreateSvg("John Doe", options));
        Assert.Equal("options", exception.ParamName);
    }

    [Theory]
    [InlineData("\u0001\u0002")]
    [InlineData("\u200B\u200B")]
    [InlineData("\u202E")]
    public void CreateSvg_RendersAPlaceholderWhenTheNameHasNothingVisible(string name)
    {
        var svg = AvatarGenerator.CreateSvg(name, new AvatarOptions());

        Assert.Equal("?", GetRenderedBigram(svg));
    }

    [Theory]
    [InlineData("O'Brien", "OB")]
    [InlineData("Jean-Pierre", "JP")]
    [InlineData("Mary-Jane Watson", "MW")]
    [InlineData("J.R.R. Tolkien", "JT")]
    [InlineData("O’Brien", "OB")]
    [InlineData("van der Berg", "vB")]
    [InlineData("山田太郎", "山田")]
    public void CreateSvg_SplitsNamesOnConnectorsAsWellAsWhitespace(string name, string expectedBigram)
    {
        var svg = AvatarGenerator.CreateSvg(name, new AvatarOptions());

        Assert.Equal(expectedBigram, GetRenderedBigram(svg));
    }

    [Theory]
    [InlineData("\u200BAlice Smith", "AS")]
    [InlineData("\u202EAlice Smith", "AS")]
    [InlineData("\u0301abc", "ab")]
    public void CreateSvg_SkipsZeroWidthAndFormatCharactersWhenPickingTheBigram(string name, string expectedBigram)
    {
        var svg = AvatarGenerator.CreateSvg(name, new AvatarOptions());

        Assert.Equal(expectedBigram, GetRenderedBigram(svg));
    }

    [Theory]
    [InlineData("John Doe (Acme)", "JA")]
    [InlineData("\"Bob\" Smith", "BS")]
    [InlineData("«Bob» “Smith”", "BS")]
    [InlineData("@john", "jo")]
    [InlineData("#42", "42")]
    [InlineData("(J)", "J")]
    [InlineData("R&D", "RD")]
    [InlineData("「山田」", "山田")]
    [InlineData("John Doe (?)", "JD")]
    [InlineData("! Doe", "Do")]
    [InlineData("(\u200BAcme) Doe", "AD")]
    [InlineData("($) Doe", "$D")]
    [InlineData("(😀) Doe", "😀D")]
    public void CreateSvg_SkipsPunctuationWhenPickingTheBigram(string name, string expectedBigram)
    {
        var svg = AvatarGenerator.CreateSvg(name, new AvatarOptions());

        Assert.Equal(expectedBigram, GetRenderedBigram(svg));
    }

    [Theory]
    [InlineData("#\uFE0F\u20E3 Doe", "#\uFE0F\u20E3D")]
    [InlineData("John \u203C\uFE0F", "J\u203C\uFE0F")]
    [InlineData("John #\u20E3", "Jo")]
    public void CreateSvg_KeepsTheEmojiMadeFromPunctuation(string name, string expectedBigram)
    {
        var svg = AvatarGenerator.CreateSvg(name, new AvatarOptions());

        Assert.Equal(expectedBigram, GetRenderedBigram(svg));
    }

    [Theory]
    [InlineData("!", "!")]
    [InlineData("(?)", "(?")]
    [InlineData("?? !!", "?!")]
    [InlineData("\u200B@", "@")]
    public void CreateSvg_UsesPunctuationWhenTheNameHasNothingElse(string name, string expectedBigram)
    {
        var svg = AvatarGenerator.CreateSvg(name, new AvatarOptions());

        Assert.Equal(expectedBigram, GetRenderedBigram(svg));
    }

    [Theory]
    [InlineData("WM", "64")]
    [InlineData("ÉÑ", "64")]
    [InlineData("山", "64")]
    [InlineData("A山", "64")]
    [InlineData("山田", "51.2")]
    [InlineData("ＡＢ", "51.2")]
    [InlineData("한국", "51.2")]
    [InlineData("\u1112\u1161\u11AB\u1100\u116E\u11A8", "51.2")] // the same syllables, decomposed
    [InlineData("\u2764\u2764", "51.2")]
    [InlineData("😀", "64")]
    [InlineData("A😀", "51.2")]
    [InlineData("山😀", "42.67")]
    [InlineData("😀😀", "36.57")]
    [InlineData("👨‍👩‍👧👩‍🚀", "36.57")]
    [InlineData("🇫🇷👩🏽‍💻", "36.57")]
    [InlineData("1\uFE0F\u20E3\u2764\uFE0F", "36.57")]
    public void CreateSvg_ReducesTheFontOfTheBigramsWiderThanTheShape(string bigram, string expectedFontSize)
    {
        foreach (var shape in Enum.GetValues<AvatarShape>())
        {
            var svg = AvatarGenerator.CreateSvg("John Doe", new AvatarOptions { Bigram = bigram, Size = 128, Shape = shape });

            Assert.Contains($" font-size=\"{expectedFontSize}\">", svg);
        }
    }

    [Fact]
    public void CreateSvg_ReducesTheFontOfTheBigramExtractedFromTheName()
    {
        Assert.Contains(" font-size=\"51.2\">山田</text>", AvatarGenerator.CreateSvg("山田太郎", new AvatarOptions { Size = 128 }));
        Assert.Contains(" font-size=\"36.57\">👨‍👩‍👧👩‍🚀</text>", AvatarGenerator.CreateSvg("👨‍👩‍👧 👩‍🚀", new AvatarOptions { Size = 128 }));
    }

    [Fact]
    public void CreateSvg_ExtractBigram_TakesTwoGraphemeClustersFromASingleWord()
    {
        var svg = AvatarGenerator.CreateSvg("\U0001F469\U0001F3FD‍\U0001F4BB\U0001F600x", new AvatarOptions());
        var bigram = GetRenderedBigram(svg);

        Assert.Equal("\U0001F469\U0001F3FD‍\U0001F4BB\U0001F600", bigram);
        Assert.Equal(2, new StringInfo(bigram).LengthInTextElements);
    }

    [Fact]
    public void CreateSvg_ReducesAPathologicalGraphemeClusterToItsBaseCharacter()
    {
        var name = "A" + new string('\u0301', 100_000) + " Doe";

        var svg = AvatarGenerator.CreateSvg(name, new AvatarOptions());

        Assert.Equal("AD", GetRenderedBigram(svg));
        Assert.HasCountLessThan(512, svg);
    }

    [Fact]
    public void CreateSvg_UsesTheAccessibleLabelWhenProvided()
    {
        var options = new AvatarOptions
        {
            AccessibleLabel = "John Doe",
        };

        var svg = AvatarGenerator.CreateSvg("John Doe", options);

        Assert.Contains("role=\"img\" aria-label=\"John Doe\"", svg);
        Assert.Equal("JD", GetRenderedBigram(svg));
    }

    [Fact]
    public void CreateSvg_RemovesCharactersThatAreInvalidInXmlFromTheAccessibleLabel()
    {
        var options = new AvatarOptions
        {
            AccessibleLabel = "John\u0001 Doe",
        };

        var svg = AvatarGenerator.CreateSvg("John Doe", options);

        Assert.Contains("aria-label=\"John Doe\"", svg);
        var document = new XmlDocument();
        document.LoadXml(svg);
    }

    [Fact]
    public void CreateSvg_HidesTheAvatarFromAssistiveTechnologiesWhenDecorative()
    {
        var options = new AvatarOptions
        {
            IsDecorative = true,
            AccessibleLabel = "ignored",
        };

        var svg = AvatarGenerator.CreateSvg("John Doe", options);

        Assert.Contains("aria-hidden=\"true\" focusable=\"false\"", svg);
        Assert.DoesNotContain("aria-label", svg);
        Assert.DoesNotContain("role=\"img\"", svg);
    }

    [Theory]
    [InlineData("John Doe", "#cfdade")]
    [InlineData("John Michael Doe", "#1abc9c")]
    [InlineData("JD", "#34495e")]
    [InlineData("John", "#27ae60")]
    [InlineData("J", "#2ecc71")]
    [InlineData("Jane Roe", "#1abc9c")]
    public void CreateSvg_MapsANameToAStableColor(string name, string expectedBackgroundColor)
    {
        // The name-to-color mapping is the package's contract. It changes if the hash algorithm,
        // the palette order, or the palette size changes.
        var svg = AvatarGenerator.CreateSvg(name, new AvatarOptions());

        Assert.Equal(expectedBackgroundColor, GetBackgroundFill(svg));
    }

    [Fact]
    public void CreateSvg_IgnoresSurroundingWhitespaceWhenSelectingTheColor()
    {
        var padded = AvatarGenerator.CreateSvg("  John Doe  ", new AvatarOptions());

        Assert.Equal(GetBackgroundFill(AvatarGenerator.CreateSvg("John Doe", new AvatarOptions())), GetBackgroundFill(padded));
    }

    [Fact]
    public void CreateSvg_UsesDifferentColorsForDifferentNames()
    {
        var options = new AvatarOptions();
        options.Palette.Clear();
        options.Palette.Add(new AvatarColorPair("#010101", "#fefefe"));
        options.Palette.Add(new AvatarColorPair("#020202", "#ededed"));
        options.Palette.Add(new AvatarColorPair("#030303", "#dcdcdc"));

        var first = GetBackgroundFill(AvatarGenerator.CreateSvg("John Doe", options));
        var second = GetBackgroundFill(AvatarGenerator.CreateSvg("Jane Roe", options));

        Assert.NotEqual(first, second);
    }

    [Fact]
    [RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    public void CreateSvg_UsesTheSameColorForComposedAndDecomposedNames()
    {
        // Normalization needs ICU. Under InvariantGlobalization these two names select different
        // palette entries, which is why this test does not run in that mode. See the readme.
        var composed = AvatarGenerator.CreateSvg("Éric Doe", new AvatarOptions());
        var decomposed = AvatarGenerator.CreateSvg("E\u0301ric Doe", new AvatarOptions());

        Assert.Equal(GetBackgroundFill(composed), GetBackgroundFill(decomposed));
    }

    [Fact]
    public void CreateScene_UsesDefaultOptionsWhenNoneProvided()
    {
        var scene = AvatarGenerator.CreateScene("John Doe");

        Assert.Equal((64d, 64d), (scene.Width, scene.Height));
        Assert.Equal(AfmTextMeasurer.Default.FontFamily, scene.FontFamily);
        Assert.Equal("JD", scene.Title);
        Assert.Null(scene.Background);
        var circle = Assert.IsType<SceneCircle>(scene.Root.Children[0]);
        Assert.Equal((32d, 32d, 32d), (circle.CenterX, circle.CenterY, circle.Radius));
    }

    [Theory]
    [InlineData("John Doe")]
    [InlineData("Ada Lovelace")]
    [InlineData("山田太郎")]
    [InlineData("Jean-Pierre")]
    [InlineData("\u200B")]
    [InlineData("<Ada> & Lovelace")]
    public void CreateScene_UsesTheBigramAndTheColorsOfCreateSvg(string name)
    {
        var svg = AvatarGenerator.CreateSvg(name);
        var scene = AvatarGenerator.CreateScene(name);

        var document = new XmlDocument();
        document.LoadXml(svg);
        var text = GetText(scene);
        Assert.Equal(document.DocumentElement!.LastChild!.InnerText, text.Text);
        Assert.Equal(SceneColor.Parse(GetBackgroundFill(svg)), Assert.IsType<SolidPaint>(GetBackground(scene).Fill).Color);
        Assert.Equal(SceneColor.Parse(document.DocumentElement.LastChild.Attributes!["fill"]!.Value), text.Color);
    }

    [Fact]
    public void CreateScene_RendersSquareShapes()
    {
        var square = Assert.IsType<SceneRectangle>(GetBackground(AvatarGenerator.CreateScene("John Doe", new AvatarOptions { Shape = AvatarShape.Square, Size = 50 })));
        Assert.Equal((0d, 0d, 50d, 50d, 0d), (square.X, square.Y, square.Width, square.Height, square.CornerRadius));

        var rounded = Assert.IsType<SceneRectangle>(GetBackground(AvatarGenerator.CreateScene("John Doe", new AvatarOptions { Shape = AvatarShape.RoundedSquare, Size = 50 })));
        Assert.Equal((0d, 0d, 50d, 50d, 12.5d), (rounded.X, rounded.Y, rounded.Width, rounded.Height, rounded.CornerRadius));
    }

    [Fact]
    public void CreateScene_CentersTheCapitalLettersOfHelvetica()
    {
        var scene = AvatarGenerator.CreateScene("John Doe", new AvatarOptions { Size = 100 });
        var text = GetText(scene);
        var metrics = AfmTextMeasurer.Default.Measure("JD", text.Font);

        Assert.Equal(SceneTextAnchor.Middle, text.Anchor);
        Assert.Equal(50, text.X);
        Assert.Equal(new SceneFont(50, Weight: SceneFont.BoldWeight), text.Font);
        Assert.Equal(metrics.Width, text.MeasuredWidth);
        Assert.Null(scene.Fonts);

        // The ascender of the AFM metrics is the height of the capital letters: they span the middle of the avatar
        Assert.Equal(0.718 * 50, metrics.Ascent, 1e-9);
        Assert.Equal(50, text.Y - (metrics.Ascent / 2), 1e-9);
    }

    [Fact]
    public void CreateScene_CentersTheLineBoxOfAFontFile()
    {
        var measurer = SceneImageRenderer.CreateMeasurer();
        var text = GetText(AvatarGenerator.CreateScene("John Doe", new AvatarOptions { Size = 100 }, measurer));
        var metrics = measurer.Measure("JD", text.Font);

        Assert.Equal(50, text.Y - metrics.Ascent + (metrics.Height / 2), 1e-9);
    }

    [Fact]
    public void CreateScene_ShrinksInitialsWiderThanTheShape()
    {
        var text = GetText(AvatarGenerator.CreateScene("Wolfgang Mozart", new AvatarOptions { Size = 100 }));

        Assert.Equal("WM", text.Text);
        Assert.True(text.Font.Size < 50);
        Assert.Equal(80, text.MeasuredWidth, 1e-9);
    }

    [Fact]
    public void CreateScene_UsesTheFontFamilyOfTheMeasurer()
    {
        var measurer = SceneImageRenderer.CreateMeasurer();
        var scene = AvatarGenerator.CreateScene("John Doe", new AvatarOptions(), measurer);

        Assert.Equal(measurer.FontFamily, scene.FontFamily);
        Assert.Equal(measurer.Measure("JD", GetText(scene).Font).Width, GetText(scene).MeasuredWidth);
    }

    [Fact]
    public void CreateScene_DrawsWithTheFontsOfTheMeasurer()
    {
        var fonts = new SceneFontCollection(LoadFontFace("LiberationSans-Bold.woff2"), LoadFontFace("NotoSansCJKjp-Regular.subset.otf"));
        var measurer = SceneImageRenderer.CreateMeasurer(new SceneImageOptions { Fonts = fonts });
        var options = new AvatarOptions { Size = 128 };
        options.Palette.Clear();
        options.Palette.Add(new AvatarColorPair("#000000", "#ffffff"));

        var scene = AvatarGenerator.CreateScene("\u65E5\u672C", options, measurer);
        Assert.Same(fonts, scene.Fonts);
        Assert.Equal(fonts.FontFamily, scene.FontFamily);

        // Liberation Sans has no Japanese characters: the fallback font draws them
        using var image = scene.ToImage();
        var (left, top, right, bottom) = GetInkBounds(image);
        Assert.True(right - left > 40, $"The initials span {left}..{right} horizontally");
        Assert.True(Math.Abs(((top + bottom) / 2d) - 63.5) <= 6, $"The initials span {top}..{bottom} vertically");
    }

    [Fact]
    public void CreateScene_EmbedsTheFontsOfTheMeasurerInTheSvg()
    {
        var fonts = new SceneFontCollection(LoadFontFace("LiberationSans-Bold.woff2"));
        var scene = AvatarGenerator.CreateScene("John Doe", new AvatarOptions(), SceneImageRenderer.CreateMeasurer(new SceneImageOptions { Fonts = fonts }));

        var svg = SvgSceneRenderer.Render(scene, new SvgRenderOptions { EmbedFonts = true });
        Assert.Contains("@font-face", svg);
    }

    [Fact]
    public void CreateScene_UsesTheAccessibleLabelAsTitle()
    {
        Assert.Equal("Ada Lovelace", AvatarGenerator.CreateScene("Ada Lovelace", new AvatarOptions { AccessibleLabel = "Ada\u0007 Lovelace" }).Title);
        Assert.Null(AvatarGenerator.CreateScene("Ada Lovelace", new AvatarOptions { AccessibleLabel = "Ada Lovelace", IsDecorative = true }).Title);
    }

    [Theory]
    [InlineData("var(--accent)")]
    [InlineData("currentColor")]
    public void CreateScene_ThrowsWhenAPaletteColorIsNotSupported(string color)
    {
        var options = new AvatarOptions();
        options.Palette.Add(new AvatarColorPair("#ffffff", color));

        var exception = Assert.Throws<ArgumentException>(() => AvatarGenerator.CreateScene("John Doe", options));
        Assert.Equal("options", exception.ParamName);
        Assert.Contains("index 11", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CreateScene_ValidatesItsArguments()
    {
        Assert.Throws<ArgumentNullException>("options", () => AvatarGenerator.CreateScene("John Doe", null!));
        Assert.Throws<ArgumentException>("name", () => AvatarGenerator.CreateScene(" "));
        Assert.Throws<ArgumentOutOfRangeException>("options.Size", () => AvatarGenerator.CreateScene("John Doe", new AvatarOptions { Size = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>("options", () => AvatarGenerator.CreateScene("John Doe", new AvatarOptions { Shape = (AvatarShape)42 }));

        var options = new AvatarOptions();
        options.Palette.Clear();
        Assert.Throws<ArgumentException>("options", () => AvatarGenerator.CreateScene("John Doe", options));
    }

    [Theory]
    [InlineData(AvatarShape.Round)]
    [InlineData(AvatarShape.Square)]
    [InlineData(AvatarShape.RoundedSquare)]
    public void CreateScene_DrawsTheInitialsInTheMiddleOfTheImage(AvatarShape shape)
    {
        var options = new AvatarOptions { Shape = shape, Size = 128 };
        options.Palette.Clear();
        options.Palette.Add(new AvatarColorPair("#000000", "#ffffff"));
        using var image = AvatarGenerator.CreateScene("Hugo Hill", options, SceneImageRenderer.CreateMeasurer()).ToImage();

        var (left, top, right, bottom) = GetInkBounds(image);

        // "HH" has no descender: the capitals are centered within a few pixels
        Assert.True(Math.Abs(((left + right) / 2d) - 63.5) <= 2, $"The initials span {left}..{right} horizontally");
        Assert.True(Math.Abs(((top + bottom) / 2d) - 63.5) <= 4, $"The initials span {top}..{bottom} vertically");
    }

    /// <summary>Gets the bounds of the light pixels: the initials, drawn in white on black.</summary>
    private static (int Left, int Top, int Right, int Bottom) GetInkBounds(Image<Rgba32> image)
    {
        var pixels = new byte[image.Width * image.Height * 4];
        image.Frames[0].CopyPixelBytesTo(pixels);
        var (left, top, right, bottom) = (int.MaxValue, int.MaxValue, int.MinValue, int.MinValue);
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                var offset = ((y * image.Width) + x) * 4;
                if (pixels[offset] > 127 && pixels[offset + 3] > 127)
                {
                    (left, top, right, bottom) = (Math.Min(left, x), Math.Min(top, y), Math.Max(right, x), Math.Max(bottom, y));
                }
            }
        }

        return (left, top, right, bottom);
    }

    private static SceneFontFace LoadFontFace(string fileName) => SceneFontFace.Load(Path.Combine(AppContext.BaseDirectory, "TestData", fileName))[0];

    private static SceneShape GetBackground(Scene scene) => Assert.IsAssignableTo<SceneShape>(scene.Root.Children[0]);

    private static SceneText GetText(Scene scene) => Assert.IsType<SceneText>(scene.Root.Children[1]);

    private static string GetBackgroundFill(string svg)
    {
        const string Fill = "fill=\"";
        var startIndex = svg.IndexOf(Fill, StringComparison.Ordinal);
        Assert.True(startIndex >= 0);

        startIndex += Fill.Length;
        var endIndex = svg.IndexOf('"', startIndex, StringComparison.Ordinal);
        Assert.True(endIndex > startIndex);

        return svg[startIndex..endIndex];
    }

    private static string GetRenderedBigram(string svg)
    {
        var textStart = svg.IndexOf("<text ", StringComparison.Ordinal);
        Assert.True(textStart >= 0);

        textStart = svg.IndexOf('>', textStart, StringComparison.Ordinal);
        Assert.True(textStart >= 0);

        var textEnd = svg.IndexOf("</text>", textStart, StringComparison.Ordinal);
        Assert.True(textEnd > textStart);

        return svg[(textStart + 1)..textEnd];
    }

    private static double GetContrastRatio(string firstColor, string secondColor)
    {
        var firstLuminance = GetRelativeLuminance(firstColor);
        var secondLuminance = GetRelativeLuminance(secondColor);
        var brightest = Math.Max(firstLuminance, secondLuminance);
        var darkest = Math.Min(firstLuminance, secondLuminance);
        return (brightest + 0.05) / (darkest + 0.05);
    }

    private static double GetRelativeLuminance(string hexColor)
    {
        Assert.StartsWith("#", hexColor);
        Assert.HasCount(7, hexColor);

        var red = Convert.ToInt32(hexColor[1..3], fromBase: 16) / 255d;
        var green = Convert.ToInt32(hexColor[3..5], fromBase: 16) / 255d;
        var blue = Convert.ToInt32(hexColor[5..7], fromBase: 16) / 255d;
        return 0.2126 * ToLinear(red) + 0.7152 * ToLinear(green) + 0.0722 * ToLinear(blue);
    }

    private static double ToLinear(double component)
    {
        if (component <= 0.03928)
            return component / 12.92;

        return Math.Pow((component + 0.055) / 1.055, 2.4);
    }

    private const string UpdateDocumentationImagesVariable = "MEZIANTOU_AVATAR_UPDATE_DOCS_IMAGES";

    /// <summary>
    /// Compares an avatar with the image of the documentation (docs/Avatar/images). With the environment variable
    /// <see cref="UpdateDocumentationImagesVariable"/> set to 1, a missing or different image is written instead.
    /// </summary>
    private static void AssertDocumentationImage(string name, string svg)
    {
        var path = Path.Combine(GetRepositoryRoot(), "docs", "Avatar", "images", name + ".svg");
        if (File.Exists(path) && string.Equals(File.ReadAllText(path), svg, StringComparison.Ordinal))
            return;

        if (Environment.GetEnvironmentVariable(UpdateDocumentationImagesVariable) is not "1")
        {
            Assert.Fail($"docs/Avatar/images/{name}.svg is missing or different. Run the test with the environment variable {UpdateDocumentationImagesVariable}=1 to write the image, look at it, and commit it.");
        }

        // The test runs for each target framework at the same time: publish the file with a rename
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temporaryPath, svg);
        File.Move(temporaryPath, path, overwrite: true);
    }

    /// <summary>
    /// Compares the pixels of an avatar with the PNG of the documentation (docs/Avatar/images). With the environment
    /// variable <see cref="UpdateDocumentationImagesVariable"/> set to 1, a missing or different image is written instead.
    /// </summary>
    private static void AssertDocumentationPng(string name, Image<Rgba32> image)
    {
        var path = Path.Combine(GetRepositoryRoot(), "docs", "Avatar", "images", name + ".png");
        if (File.Exists(path) && HasSamePixels(path, image))
            return;

        if (Environment.GetEnvironmentVariable(UpdateDocumentationImagesVariable) is not "1")
        {
            Assert.Fail($"docs/Avatar/images/{name}.png is missing or different. Run the test with the environment variable {UpdateDocumentationImagesVariable}=1 to write the image, look at it, and commit it.");
        }

        // The test runs for each target framework at the same time: publish the file with a rename
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using (var stream = File.Create(temporaryPath))
        {
            image.Save(stream, new PngEncoder { Effort = 9 });
        }

        File.Move(temporaryPath, path, overwrite: true);
    }

    private static bool HasSamePixels(string expectedPath, Image<Rgba32> actual)
    {
        using var expected = Image.Load<Rgba32>(expectedPath);
        if (expected.Size != actual.Size)
            return false;

        var expectedBytes = new byte[expected.Width * expected.Height * 4];
        var actualBytes = new byte[expectedBytes.Length];
        expected.Frames[0].CopyPixelBytesTo(expectedBytes);
        actual.Frames[0].CopyPixelBytesTo(actualBytes);
        return expectedBytes.AsSpan().SequenceEqual(actualBytes);
    }

    // The deterministic builds of CI map the source paths to /_/, so the root is found from the test assembly
    private static string GetRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Path.Exists(Path.Combine(directory.FullName, ".git")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("The Git repository root cannot be found.");
    }

    [Fact]
    public void CreateSvg_LongRunOfMarks_IsLinear()
    {
        // Four times the input takes about four times the time when linear, and sixteen times when quadratic
        Measure(1_000);
        var small = Measure(25_000);
        var large = Measure(100_000);
        Assert.True(large < (8 * small) + TimeSpan.FromMilliseconds(100), $"25,000 marks took {small}, 100,000 marks took {large}");

        static TimeSpan Measure(int count)
        {
            // The marks are in the opposite of the canonical order
            var text = "a" + string.Concat(Enumerable.Repeat("\u0301\u0327", count / 2));
            var stopwatch = ThreadCpuStopwatch.StartNew();
            var svg = AvatarGenerator.CreateSvg(text);
            var elapsed = stopwatch.Elapsed;
            Assert.StartsWith("<svg", svg, StringComparison.Ordinal);
            return elapsed;
        }
    }
}
