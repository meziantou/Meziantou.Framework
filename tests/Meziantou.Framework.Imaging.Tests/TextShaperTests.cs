using System.Buffers.Binary;
using Meziantou.Framework.Imaging.CorpusGenerator.Common;
using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.Imaging.TestHarness.Fixtures;
using Meziantou.Framework.Imaging.Typography;

namespace Meziantou.Framework.Imaging.Tests;

/// <summary>
/// What the shaper does to a text before and after the lookups of the font: the form of the characters, clusters,
/// invisible characters, the features that are applied, and the limits. The lookups themselves are covered by the
/// suites of <c>Conformance/ShapingSuiteTests</c> and <c>Conformance/ShapingConformanceTests</c>.
/// </summary>
public sealed class TextShaperTests
{
    private static Font Boxes { get; } = FontTestSupport.Load(FontSamples.Boxes());

    [Fact]
    public void CharactersAreMappedToGlyphsWithTheirAdvances()
    {
        var buffer = Shape(Boxes, "AB C");

        // A (glyph 2, 1024 units), B (3, 512), space (1, 512), C (4, 768). The kerning of the pair A B, -128, is split
        // between the advance of A and the advance and offset of B.
        Assert.Equal("2=0+960|3=1@-64,0+448|1=2+512|4=3+768", Format(buffer));
    }

    [Fact]
    public void Documentation_Shape()
    {
        var path = FixtureRoot.GetDirectory() / "fonts" / "noto-sans" / "NotoSans-Regular.subset.ttf";
        var face = FontLoader.Load(File.ReadAllBytes(path), new PooledFontEnvironment(FontResourceLimits.Default, 64 * 1024 * 1024))[0];

        #region Fonts_Shape
        static string Shape(FontFace face, string text, params ReadOnlySpan<ShapingFeature> features)
        {
            var buffer = new GlyphBuffer(face.Data.Limits);
            TextShaper.AddText(buffer, text);
            TextShaper.Shape(buffer, face, UnicodeScript.Latin, languages: [], isRightToLeft: false, features);

            // Each glyph: its identifier, the index of the first character of its cluster, and its advance in font units
            var glyphs = new List<string>();
            for (var i = 0; i < buffer.Length; i++)
            {
                glyphs.Add(string.Create(CultureInfo.InvariantCulture, $"{buffer.Info[i].Glyph}@{buffer.Info[i].Cluster}+{buffer.Positions[i].XAdvance}"));
            }

            return string.Join(' ', glyphs);
        }

        // The pair "AV" is kerned: the advance of A is reduced
        Assert.Equal("34@0+599 55@1+600", Shape(face, "AV"));

        // The features to turn on or off, besides the default ones
        Assert.Equal("34@0+639 55@1+600", Shape(face, "AV", new ShapingFeature("kern", 0)));
        #endregion
    }

    [Fact]
    public void Documentation_SplitRuns()
    {
        #region Fonts_SplitRuns
        // English, then Hebrew with a number: the runs are given from left to right
        var text = "Hi \u05E9\u05DC\u05D5\u05DD 42";
        var runs = TextShaper.SplitRuns(text);

        Assert.Equal(
        [
            new ShapingRun(Index: 0, Length: 3, UnicodeScript.Latin, BidiLevel: 0),
            new ShapingRun(Index: 8, Length: 2, UnicodeScript.Hebrew, BidiLevel: 2),
            new ShapingRun(Index: 3, Length: 5, UnicodeScript.Hebrew, BidiLevel: 1),
        ], runs);

        // Each run is shaped on its own, with its script and its direction
        Assert.True(runs[2].IsRightToLeft);
        #endregion
    }

    [Theory]
    [InlineData("", UnicodeBidiDirection.Auto, "")]
    [InlineData("abc", UnicodeBidiDirection.Auto, "0+3 Latin 0")]
    [InlineData("abc", UnicodeBidiDirection.RightToLeft, "0+3 Latin 2")]
    [InlineData("\u05D0\u05D1 cd \u05D2", UnicodeBidiDirection.Auto, "6+1 Hebrew 1|5+1 Latin 1|3+2 Latin 2|0+3 Hebrew 1")]
    [InlineData("ab \u0627\u0644 \U0001F600", UnicodeBidiDirection.LeftToRight, "0+3 Latin 0|3+2 Arabic 1|5+3 Arabic 0")]

    // The white space at the end of the line has the level of the paragraph: it is displayed at the end of the line
    [InlineData("a\u202B\u05D0 ", UnicodeBidiDirection.Auto, "0+2 Latin 0|2+1 Hebrew 1|3+1 Hebrew 0")]
    [InlineData("\u05D0\u202Aab ", UnicodeBidiDirection.Auto, "4+1 Latin 1|2+2 Latin 2|0+2 Hebrew 1")]
    public void SplitRunsGivesRunsOfOneScriptAndOneLevelFromLeftToRight(string text, UnicodeBidiDirection direction, string expected)
    {
        var runs = TextShaper.SplitRuns(text, direction);

        Assert.Equal(expected, string.Join('|', runs.Select(run => string.Create(CultureInfo.InvariantCulture, $"{run.Index}+{run.Length} {run.Script} {run.BidiLevel}"))));
        Assert.Equal(text.Length, runs.Sum(run => run.Length));
    }

    [Fact]
    public void ACharacterAndItsMarkUseTheComposedGlyphWhenTheFontHasIt()
    {
        // The font has U+00C1, a composite glyph (10), and the combining acute accent (9).
        Assert.Equal("10=0+1024", Format(Shape(Boxes, "\u00C1")));
        Assert.Equal("10=0+1024", Format(Shape(Boxes, "A\u0301")));

        // A font without the composed character: the character is decomposed into what the font has. The mark has no
        // advance in this font, and is drawn where it is.
        var builder = FontSamples.Boxes();
        builder.CharacterMap.Remove(0x00C1);
        var font = FontTestSupport.Load(builder);
        Assert.Equal("2=0+1024|9=0+0", Format(Shape(font, "\u00C1")));
        Assert.Equal("2=0+1024|9=0+0", Format(Shape(font, "A\u0301")));

        // Neither the composed character nor its mark: the character is missing, as a whole. A mark that is missing is
        // still a mark: the missing glyph, whose ink is 384 units wide from 64, does not move the pen and is placed like
        // the mark above it stands for, in the middle of the advance of A and 64 units over its top, 768.
        builder.CharacterMap.Remove(0x0301);
        font = FontTestSupport.Load(builder);
        Assert.Equal("0=0+512", Format(Shape(font, "\u00C1")));
        Assert.Equal("2=0+1024|0=0@-768,832+0", Format(Shape(font, "A\u0301")));
    }

    [Fact]
    public void AMarkPlacedFromItsShapeHasNoAdvanceWhateverTheClassOfItsGlyph()
    {
        // The marks above and below have the glyph of C, whose advance is 768. Without glyph classes, it is a mark here.
        var builder = FontSamples.Boxes();
        builder.CharacterMap.Remove(0x00C1);
        builder.CharacterMap[0x0301] = FontSamples.BoxC;
        builder.CharacterMap[0x0323] = FontSamples.BoxC;
        var font = FontTestSupport.Load(builder);
        var expected = Format(Shape(font, "A\u0323\u0301 A"));
        Assert.Matches(@"^2=0\+1024\|4=0@-\d+,-\d+\+0\|4=0@-\d+,\d+\+0\|1=3\+512\|2=4\+1024$", expected);

        // A font whose table of glyph classes says that this glyph is a base
        builder.RawTables["GDEF"] = [0, 1, 0, 0, 0, 12, 0, 0, 0, 0, 0, 0, 0, 1, 0, (byte)FontSamples.BoxC, 0, 1, 0, 1];
        Assert.Equal(expected, Format(Shape(FontTestSupport.Load(builder), "A\u0323\u0301 A")));

        // The model of Hangul keeps the advances of its marks, but the ones that are placed this way lose it too
        builder.CharacterMap[0xC617] = FontSamples.BoxA;
        var hangul = new GlyphBuffer(FontResourceLimits.Default);
        TextShaper.AddText(hangul, "\uC617\u0323\u0301 \uC617");
        TextShaper.Shape(hangul, FontTestSupport.Load(builder).Face, UnicodeScript.Hangul, languages: [], isRightToLeft: false, []);
        Assert.Equal(expected, Format(hangul));
    }

    [Fact]
    public void ADecomposedCharacterIsComposedAsFarAsTheFontCanWhateverTheTextAroundItIs()
    {
        // The Indic model decomposes every letter: the letter and its nukta are the precomposed letter again, in a text
        // without mark as in a text that has some.
        var builder = FontSamples.Boxes();
        builder.CharacterMap[0x0933] = FontSamples.BoxA;
        builder.CharacterMap[0x093C] = FontSamples.BoxB;
        builder.CharacterMap[0x0934] = FontSamples.BoxC;
        builder.CharacterMap[0x0947] = FontSamples.BoxB;
        var font = FontTestSupport.Load(builder);
        Assert.Equal("4", Glyphs(font, "\u0934", UnicodeScript.Devanagari));
        Assert.Equal("4", Glyphs(font, "\u0933\u093C", UnicodeScript.Devanagari));
        Assert.Equal("4 1 2 3", Glyphs(font, "\u0934 \u0933\u0947", UnicodeScript.Devanagari));

        // U+1E69 is an s with a dot below, then a dot above. The font has the s with a dot above only: the s takes it,
        // and the dot below follows.
        builder = FontSamples.Boxes();
        builder.CharacterMap['s'] = FontSamples.BoxA;
        builder.CharacterMap[0x0323] = FontSamples.BoxB;
        builder.CharacterMap[0x0307] = FontSamples.Boxa;
        builder.CharacterMap[0x1E61] = FontSamples.BoxC;
        font = FontTestSupport.Load(builder);
        Assert.Equal("4 3", Glyphs(font, "\u1E69", UnicodeScript.Latin));
        Assert.Equal("4 3", Glyphs(font, "s\u0307\u0323", UnicodeScript.Latin));
        Assert.Equal("4 3 1 2 3", Glyphs(font, "\u1E69 s\u0323", UnicodeScript.Latin));
    }

    [Fact]
    public void ACharacterAndWhatContinuesItAreOneCluster()
    {
        var builder = FontSamples.Boxes();
        builder.CharacterMap.Remove(0x00C1);
        builder.CharacterMap[0x1F600] = FontSamples.BoxA;
        builder.CharacterMap[0x1F3FB] = FontSamples.BoxB;
        builder.CharacterMap[0x1F1E6] = FontSamples.BoxC;
        var font = FontTestSupport.Load(builder);

        // A mark belongs to the cluster of its base; so do the modifier of an emoji, what a zero width joiner joins, and
        // the second regional indicator of a pair. The clusters are indices in the UTF-16 text.
        // The mark does not come between A and B either: the pair is kerned. The mark stays in the middle of A, whose
        // advance the kerning made 64 units shorter.
        Assert.Equal("2=0+960|9=0@64,0+0|3=2@-64,0+448", Format(Shape(font, "A\u0301B")));
        Assert.Equal("2=0+960|3=0@-64,0+480|2=4@32,0+1056", Format(Shape(font, "\U0001F600\U0001F3FB\U0001F600")));
        Assert.Equal("4=0+768|4=0+768|4=4+768|4=4+768|4=8+768", Format(Shape(font, "\U0001F1E6\U0001F1E6\U0001F1E6\U0001F1E6\U0001F1E6")));
        Assert.Equal("2=0+1024|1=0+0|2=0+1024", Format(Shape(font, "\U0001F600\u200D\U0001F600")));
    }

    [Fact]
    public void AValueThatIsNotACharacterIsShapedAsAMissingCharacter()
    {
        // A buffer can be given any number: a surrogate, or a value beyond Unicode, after a joiner or not.
        foreach (var codePoint in new[] { 0xD800, 0xDFFF, 0x110000, int.MaxValue, -2, int.MinValue })
        {
            var buffer = new GlyphBuffer(FontResourceLimits.Default);
            buffer.Add(0x200D, 0);
            buffer.Add(codePoint, 1);
            buffer.Add(codePoint, 2);
            buffer.Add('A', 3);
            TextShaper.Shape(buffer, Boxes.Face, UnicodeScript.Latin, languages: [], isRightToLeft: false, features: []);
            Assert.Equal("1=0+0|0=1+512|0=2+512|2=3+1024", Format(buffer));
        }
    }

    [Fact]
    public void AnIndicSyllableWithoutBaseKeepsItsClustersInOrder()
    {
        // A Lao mark, a vowel below and the Thai vowel drawn on the left, shaped as Tamil: the syllable has no base
        // consonant, and the vowel drawn on the left moves before the vowel below. They are one cluster.
        Assert.Equal("0=0 0=0 0=0", Clusters(Boxes, "\u0EBC\u0EB9\u0E42", UnicodeScript.Tamil));
        Assert.Equal("0=0 0=0 0=0", Clusters(Boxes, "\u0EBC\u0EB9\u0E42", UnicodeScript.Devanagari));
    }

    [Fact]
    public void AJoinerAnIndicSyllableMovesIntoTheClusterBeforeItTakesWhatFollowsItsCharacter()
    {
        // A zero width non-joiner and the halant after it are one cluster (1). The non-joiner ends the syllable of the
        // anusvara, and is drawn before it: it joins the cluster of the anusvara (0). The broken syllable of the halant,
        // a dotted circle and the halant, then starts at the character of the non-joiner: it is in cluster 0 too, so that
        // a cluster starts at a character of its own. The reference shaper leaves it in cluster 1.
        var bengali = Font.Load(FixtureRoot.GetDirectory() / "fonts" / "noto-sans-bengali" / "NotoSansBengali-Regular.ttf");
        Assert.Equal("677=0 3=0 6=0 677=0 65=0 35=3", Clusters(bengali, "\u0982\u200C\u09CD\u09A4", UnicodeScript.Bengali));

        // The vowel sign o and an anusvara after a non-joiner: the second non-joiner moves before the anusvara, and the
        // broken syllable of the nukta after it joins their cluster (1).
        var devanagari = Font.Load(FixtureRoot.GetDirectory() / "fonts" / "noto-sans-devanagari" / "NotoSansDevanagari-Regular.ttf");
        Assert.Equal("789=0 42=0 3=1 3=1 100=1 789=1 104=1", Clusters(devanagari, "\u094B\u200C\u0902\u200C\u093C", UnicodeScript.Devanagari));

        // Nothing moves: the clusters are those of the characters.
        Assert.Equal("56=0 3=1 103=1 71=3", Clusters(devanagari, "\u0915\u200C\u094D\u0924", UnicodeScript.Devanagari));
    }

    [Fact]
    public void CharactersWithoutVisibleFormBecomeInvisibleGlyphs()
    {
        // The glyph of the space, without advance: nothing is drawn, and the cluster is still there. The kerning of the
        // pair applies across it.
        Assert.Equal("2=0+960|1=1+0|3=2@-64,0+448", Format(Shape(Boxes, "A\u200BB")));
        Assert.Equal("2=0+960|1=1+0|1=2+0|3=3@-64,0+448", Format(Shape(Boxes, "A\u00AD\u2060B")));

        // A font without space: the glyphs are removed, and their characters join a neighboring cluster.
        var builder = FontSamples.Boxes();
        builder.CharacterMap.Remove(' ');
        builder.CharacterMap.Remove(0xA0);
        var font = FontTestSupport.Load(builder);
        Assert.Equal("2=0+960|3=2@-64,0+448", Format(Shape(font, "A\u200BB")));
        Assert.Equal("2=0+1024", Format(Shape(font, "A\u200B")));
        Assert.Equal("2=0+1024", Format(Shape(font, "\u200BA")));
    }

    [Fact]
    public void SpacesAndHyphensTheFontDoesNotHaveAreMadeFromTheOnesItHas()
    {
        // The font has the space (512 units), the no-break space, the hyphen-minus and the hyphen; its em is 1024 units.
        var builder = FontSamples.Boxes();
        builder.CharacterMap.Remove(0xA0);
        var font = FontTestSupport.Load(builder);
        Assert.Equal("1=0+512", Format(Shape(font, "\u00A0")));
        Assert.Equal("1=0+512|1=1+1024|1=2+341|1=3+256|1=4+171|1=5+205|1=6+64|1=7+256|1=8+227|1=9+1024", Format(Shape(font, "\u2002\u2003\u2004\u2005\u2006\u2009\u200A\u202F\u205F\u3000")));

        // The figure space is as wide as a digit and the punctuation space as a period, when the font has them.
        Assert.Equal("1=0+512|1=1+512", Format(Shape(font, "\u2007\u2008")));
        builder.CharacterMap['0'] = FontSamples.BoxC;
        builder.CharacterMap['.'] = FontSamples.BoxA;
        font = FontTestSupport.Load(builder);
        Assert.Equal("1=0+768|1=1+1024", Format(Shape(font, "\u2007\u2008")));

        // The non-breaking hyphen is drawn as the hyphen.
        Assert.Equal("12=0+512", Format(Shape(font, "\u2011")));

        // The space and the characters that are not spaces have no width of their own.
        Assert.True(TextShaper.IsSynthesizedSpace(0x2007));
        Assert.True(TextShaper.IsSynthesizedSpace(0x3000));
        Assert.False(TextShaper.IsSynthesizedSpace(' '));
        Assert.False(TextShaper.IsSynthesizedSpace('A'));
    }

    [Fact]
    public void LegacyKerningCanBeTurnedOff()
    {
        Assert.Equal("2=0+960|3=1@-64,0+448", Format(Shape(Boxes, "AB")));
        Assert.Equal("2=0+1024|3=1+512", Format(Shape(Boxes, "AB", new ShapingFeature("kern", 0))));
        Assert.Equal("2=0+960|3=1@-64,0+448", Format(Shape(Boxes, "AB", new ShapingFeature("kern", 1))));

        // B then A: 64 more units, 32 on each side. An odd adjustment gives the larger half to the second glyph.
        Assert.Equal("3=0+544|2=1@32,0+1056", Format(Shape(Boxes, "BA")));
        var builder = FontSamples.Boxes();
        builder.KerningPairs[(FontSamples.BoxA, FontSamples.BoxA)] = -3;
        Assert.Equal("2=0+1022|2=1@-1,0+1023", Format(Shape(FontTestSupport.Load(builder), "AA")));
    }

    [Fact]
    public void TheLegacyKerningOfARightToLeftRunBringsTheSameGlyphsTogether()
    {
        // The pairs of the table are those of the line: A then B, from left to right, are 128 units closer whatever the
        // direction of the text is. Half of it is taken from the advance of the glyph on the left.
        Assert.Equal("2=0+960|3=1@-64,0+448", Format(Shape(Boxes, "AB")));
        Assert.Equal("2=1+960|3=0@-64,0+448", Format(ShapeRightToLeft(Boxes, "BA")));
        Assert.Equal("3=1+544|2=0@32,0+1056", Format(ShapeRightToLeft(Boxes, "AB")));

        // An odd adjustment gives the larger half to the glyph on the right.
        var builder = FontSamples.Boxes();
        builder.KerningPairs[(FontSamples.BoxA, FontSamples.BoxA)] = -3;
        Assert.Equal("2=1+1022|2=0@-1,0+1023", Format(ShapeRightToLeft(FontTestSupport.Load(builder), "AA")));

        // The place where the glyph on the right is drawn is the one of a run written from left to right.
        var buffer = ShapeRightToLeft(Boxes, "BA");
        Assert.Equal(1024 - 128, buffer.Positions[0].XAdvance + buffer.Positions[1].XOffset);
        Assert.True(buffer.Info[0].IsUnsafeToBreak);

        static GlyphBuffer ShapeRightToLeft(Font font, string text, params ShapingFeature[] features)
        {
            var buffer = new GlyphBuffer(FontResourceLimits.Default);
            TextShaper.AddText(buffer, text);
            TextShaper.Shape(buffer, font.Face, UnicodeScript.Hebrew, languages: [], isRightToLeft: true, features);
            return buffer;
        }
    }

    [Fact]
    public void LegacyKerningCanBeTurnedOffForARange()
    {
        // A pair is kerned when the feature is on for its two glyphs.
        Assert.Equal("2=0+1024|3=1+512|2=2+960|3=3@-64,0+448", Format(Shape(Boxes, "ABAB", new ShapingFeature(ShapingFeature.ToTag("kern"), 0, Start: 0, End: 1), new ShapingFeature(ShapingFeature.ToTag("kern"), 0, Start: 1, End: 2))));
        Assert.Equal("2=0+960|3=1@-64,0+448|4=2+768|2=3+960|3=4@-64,0+448", Format(Shape(Boxes, "ABCAB", new ShapingFeature(ShapingFeature.ToTag("kern"), 0, Start: 2, End: 3))));
        Assert.Equal("2=0+1024|3=1+512|4=2+768|2=3+960|3=4@-64,0+448", Format(Shape(Boxes, "ABCAB", new ShapingFeature(ShapingFeature.ToTag("kern"), 0), new ShapingFeature(ShapingFeature.ToTag("kern"), 1, Start: 3, End: 5))));
    }

    [Theory]
    [InlineData("noto-naskh-arabic/NotoNaskhArabic-Regular.subset.ttf", UnicodeScript.Arabic, true, "\u0628\u0628\u0628 \u0628\u0628\u0628", "init")]
    [InlineData("noto-naskh-arabic/NotoNaskhArabic-Regular.subset.ttf", UnicodeScript.Arabic, true, "\u0628\u0628\u0628 \u0628\u0628\u0628", "medi")]
    [InlineData("noto-sans-devanagari/NotoSansDevanagari-Regular.ttf", UnicodeScript.Devanagari, false, "\u0915\u094D\u0915\u093F \u0915\u094D\u0915\u093F", "pres")]
    [InlineData("noto-sans-devanagari/NotoSansDevanagari-Regular.ttf", UnicodeScript.Devanagari, false, "\u0915\u094D\u0915\u093F \u0915\u094D\u0915\u093F", "half")]
    [InlineData("noto-sans-devanagari/NotoSansDevanagari-Regular.ttf", UnicodeScript.Devanagari, false, "\u0930\u094D\u0915 \u0930\u094D\u0915", "rphf")]
    [InlineData("noto-sans/NotoSans-Regular.subset.ttf", UnicodeScript.Latin, false, "ffi ffi", "liga")]
    public void AFeatureSetForARangeLeavesTheGlyphsOutsideAsTheyAre(string file, UnicodeScript script, bool isRightToLeft, string text, string tag)
    {
        // Two words: the first one is shaped as with the feature off for the whole text, the second one as if the
        // caller did not name the feature, and the same the other way.
        var face = Font.Load(FixtureRoot.GetDirectory() / "fonts" / file).Face;
        var space = text.IndexOf(' ', StringComparison.Ordinal);
        var value = ShapingFeature.ToTag(tag);
        var on = ShapeWords();
        var off = ShapeWords(new ShapingFeature(value, 0));
        Assert.NotEqual(on.First, off.First);
        Assert.NotEqual(on.Second, off.Second);

        Assert.Equal((off.First, on.Second), ShapeWords(new ShapingFeature(value, 0, Start: 0, End: space)));
        Assert.Equal((on.First, off.Second), ShapeWords(new ShapingFeature(value, 0, Start: space, End: text.Length)));
        Assert.Equal(on, ShapeWords(new ShapingFeature(value, 0, Start: text.Length, End: text.Length + 1)));

        (string First, string Second) ShapeWords(params ShapingFeature[] features)
        {
            var buffer = new GlyphBuffer(FontResourceLimits.Default);
            TextShaper.AddText(buffer, text);
            TextShaper.Shape(buffer, face, script, languages: [], isRightToLeft, features);
            var glyphs = buffer.Info.ToArray();
            return (string.Join(' ', glyphs.Where(glyph => glyph.Cluster < space).Select(glyph => glyph.Glyph)), string.Join(' ', glyphs.Where(glyph => glyph.Cluster > space).Select(glyph => glyph.Glyph)));
        }
    }

    [Fact]
    public void AFeatureOfTheModelOrOfTheDirectionSetForARangeHasItsValueOutside()
    {
        // The Indic model does not apply the ligatures: naming the feature for a range does not turn it on elsewhere.
        var builder = FontSamples.Boxes();
        builder.CharacterMap[0x0915] = FontSamples.BoxA;
        var substitutions = FontTestSupport.BuildSingleSubstitutions(("liga", FontSamples.BoxA, FontSamples.BoxB));
        "dev2"u8.CopyTo(substitutions.AsSpan(12));
        builder.RawTables["GSUB"] = substitutions;
        var face = FontTestSupport.Load(builder).Face;
        var liga = ShapingFeature.ToTag("liga");
        Assert.Equal([2, 2, 2], Shape(face, "\u0915\u0915\u0915", UnicodeScript.Devanagari, isVertical: false));
        Assert.Equal([2, 2, 2], Shape(face, "\u0915\u0915\u0915", UnicodeScript.Devanagari, isVertical: false, new ShapingFeature(liga, 0, Start: 0, End: 1)));
        Assert.Equal([3, 2, 2], Shape(face, "\u0915\u0915\u0915", UnicodeScript.Devanagari, isVertical: false, new ShapingFeature(liga, 1, Start: 0, End: 1)));

        // The vertical forms are applied to a vertical line, whether the script of the run lists them or not.
        builder = FontSamples.Boxes();
        builder.RawTables["GSUB"] = FontTestSupport.BuildSingleSubstitutions(("vert", FontSamples.BoxA, FontSamples.BoxB));
        face = FontTestSupport.Load(builder).Face;
        var vert = ShapingFeature.ToTag("vert");
        foreach (var isListed in new[] { true, false })
        {
            Assert.Equal([3, 3, 3], Shape(face, "AAA", UnicodeScript.Latin, isVertical: true));
            Assert.Equal([2, 3, 3], Shape(face, "AAA", UnicodeScript.Latin, isVertical: true, new ShapingFeature(vert, 0, Start: 0, End: 1)));
            Assert.Equal([2, 2, 3], Shape(face, "AAA", UnicodeScript.Latin, isVertical: true, new ShapingFeature(vert, 0, Start: 0, End: 2)));
            if (isListed)
            {
                "zzzz"u8.CopyTo(builder.RawTables["GSUB"].AsSpan(12));
                face = FontTestSupport.Load(builder).Face;
            }
        }

        static int[] Shape(FontFace face, string text, UnicodeScript script, bool isVertical, params ShapingFeature[] features)
        {
            using var scratch = new GlyphScratch(face.Data.Environment.CreateAllocator("test"));
            var buffer = new GlyphBuffer(FontResourceLimits.Default);
            TextShaper.AddText(buffer, text);
            TextShaper.Shape(buffer, face, script, languages: [], isRightToLeft: false, features, isVertical, isVertical ? scratch : null);
            return [.. buffer.Info.ToArray().Select(glyph => glyph.Glyph)];
        }
    }

    [Fact]
    public void AFeatureValueCannotTakeTheBitsOfTheOtherFeatures()
    {
        var builder = FontSamples.Boxes();
        builder.KerningPairs.Clear();
        builder.RawTables["GSUB"] = FontTestSupport.BuildSingleSubstitutions(("smcp", FontSamples.BoxA, FontSamples.BoxB), ("liga", FontSamples.BoxC, FontSamples.BoxB));
        var font = FontTestSupport.Load(builder);
        var second = new ShapingFeature(ShapingFeature.ToTag("smcp"), 1, Start: 1, End: 2);
        Assert.Equal([2, 3, 2], Glyphs("AAA", second));
        Assert.Equal([2, 3, 2], Glyphs("AAA", new ShapingFeature("salt", 100_000_000), second));
        Assert.Equal([2, 3, 2], Glyphs("AAA", new ShapingFeature("salt", int.MaxValue), new ShapingFeature("ss01", int.MaxValue), second));

        // No bit is left for a feature after three large values: it is as if the caller did not name it. One that is on or
        // off for the whole run needs none.
        ShapingFeature[] values = [new("salt", 255), new("ss01", 255), new("ss02", 255), new("ss03", 7)];
        Assert.Equal([2, 2, 2], Glyphs("AAA", [.. values, second]));
        Assert.Equal([3, 3, 3], Glyphs("AAA", [.. values, new ShapingFeature("smcp")]));
        Assert.Equal([3, 3, 3], Glyphs("CCC", [.. values, second with { Tag = ShapingFeature.ToTag("liga"), Value = 0 }]));
        Assert.Equal([4, 4, 4], Glyphs("CCC", [.. values, new ShapingFeature("liga", 0)]));

        // A negative value is off.
        Assert.Equal([4, 3, 3], Glyphs("CCC", new ShapingFeature(ShapingFeature.ToTag("liga"), -1, Start: 0, End: 1)));

        int[] Glyphs(string text, params ShapingFeature[] features) => [.. Shape(font, text, features).Info.ToArray().Select(glyph => glyph.Glyph)];
    }

    [Fact]
    public void AKernedPairIsUnsafeToBreakBetween()
    {
        // A text cut between the glyphs of a kerned pair would lose the adjustment: the second glyph says so.
        var buffer = Shape(Boxes, "ABC");
        Assert.Equal([false, true, false], buffer.Info.ToArray().Select(glyph => glyph.IsUnsafeToBreak));
        buffer = Shape(Boxes, "AB", new ShapingFeature("kern", 0));
        Assert.Equal([false, false], buffer.Info.ToArray().Select(glyph => glyph.IsUnsafeToBreak));
    }

    [Fact]
    public void TheCharactersOfARightToLeftRunAreMirroredUnlessTheCallerMirroredThem()
    {
        var builder = FontSamples.Boxes();
        builder.CharacterMap['('] = FontSamples.BoxA;
        builder.CharacterMap[')'] = FontSamples.BoxB;
        var font = FontTestSupport.Load(builder);

        int Shape(bool isRightToLeft, bool areCharactersMirrored)
        {
            var buffer = new GlyphBuffer(FontResourceLimits.Default);
            TextShaper.AddText(buffer, "(");
            TextShaper.Shape(buffer, font.Face, UnicodeScript.Common, languages: [], isRightToLeft, [], areCharactersMirrored: areCharactersMirrored);
            return buffer.Info[0].Glyph;
        }

        Assert.Equal(FontSamples.BoxA, Shape(isRightToLeft: false, areCharactersMirrored: false));
        Assert.Equal(FontSamples.BoxB, Shape(isRightToLeft: true, areCharactersMirrored: false));
        Assert.Equal(FontSamples.BoxA, Shape(isRightToLeft: true, areCharactersMirrored: true));
    }

    [Fact]
    public void TheLayoutTablesCanBeQueriedWithoutShaping()
    {
        var builder = FontSamples.Boxes();
        builder.RawTables["GSUB"] = FontTestSupport.BuildSingleSubstitutions(("smcp", FontSamples.BoxA, FontSamples.BoxB), ("vert", FontSamples.BoxC, FontSamples.BoxA));
        var face = FontTestSupport.Load(builder).Face;
        var smcp = ShapingFeature.ToTag("smcp");
        Assert.True(LayoutQueries.HasFeature(face, isPositioning: false, smcp));
        Assert.False(LayoutQueries.HasFeature(face, isPositioning: true, smcp));
        Assert.False(LayoutQueries.HasFeature(face, isPositioning: false, ShapingFeature.ToTag("c2sc")));
        Assert.True(LayoutQueries.HasFeature(face, isPositioning: false, UnicodeScript.Latin, smcp));

        // What a feature does to a glyph on its own.
        Assert.True(LayoutQueries.WouldSubstitute(face, UnicodeScript.Latin, smcp, FontSamples.BoxA));
        Assert.False(LayoutQueries.WouldSubstitute(face, UnicodeScript.Latin, smcp, FontSamples.BoxC));
        Assert.Equal(FontSamples.BoxB, LayoutQueries.GetSingleSubstitution(face, smcp, FontSamples.BoxA, LayoutQueries.DefaultScript));
        Assert.Equal(FontSamples.BoxC, LayoutQueries.GetSingleSubstitution(face, smcp, FontSamples.BoxC, LayoutQueries.DefaultScript));
        Assert.True(LayoutQueries.HasVerticalAlternate(face, FontSamples.BoxC));
        Assert.False(LayoutQueries.HasVerticalAlternate(face, FontSamples.BoxA));

        // A font without positioning table has the pairs of its legacy kerning table, on the advance of the first glyph.
        var (first, second) = LayoutQueries.GetPairAdjustment(Boxes.Face, ShapingFeature.ToTag("kern"), FontSamples.BoxA, FontSamples.BoxB, LayoutQueries.DefaultScript);
        Assert.Equal(-128, first.XAdvance);
        Assert.Equal(default, second);
        Assert.Equal(default, LayoutQueries.GetPairAdjustment(Boxes.Face, ShapingFeature.ToTag("kern"), FontSamples.BoxA, FontSamples.BoxC, LayoutQueries.DefaultScript));
    }

    [Theory]
    [InlineData(400, FontSamples.VariableB, FontSamples.VariableB, -50)]
    [InlineData(900, FontSamples.VariableC, FontSamples.VariableD, -90)]
    public void TheQueriesOfTheLayoutTablesGiveWhatShapingAnInstanceDoes(int weight, int expected, int expectedVertical, int expectedKerning)
    {
        // From the normalized weight 0.5, other lookups replace the ones of the features of both tables.
        var variations = new Dictionary<int, int[]> { [0] = [1], [1] = [2] };
        var builder = FontSamples.Variable();
        builder.RawTables["GSUB"] = CreateLayoutTable(
            [0, 1],
            [("smcp", [0]), ("vert", [0])],
            [SingleSubstitution(FontSamples.VariableA, FontSamples.VariableB), SingleSubstitution(FontSamples.VariableA, FontSamples.VariableC), SingleSubstitution(FontSamples.VariableA, FontSamples.VariableD)],
            CreateFeatureVariations(recordCount: 1, [(0x2000, 0x4000)], variations));
        builder.RawTables["GPOS"] = CreateLayoutTable(
            [0],
            [("kern", [0])],
            [PairAdjustment(FontSamples.VariableA, 1, _ => -50), PairAdjustment(FontSamples.VariableA, 1, _ => -90)],
            CreateFeatureVariations(recordCount: 1, [(0x2000, 0x4000)], new() { [0] = [1] }));
        var face = FontTestSupport.Load(builder).Face.WithCoordinates([weight << 16, 100 << 16]);
        var smcp = ShapingFeature.ToTag("smcp");

        var buffer = ShapeWith(cache: null, face, "A", new ShapingFeature("smcp"));
        Assert.Equal(expected, buffer.Info[0].Glyph);
        Assert.Equal(expected, LayoutQueries.GetSingleSubstitution(face, smcp, FontSamples.VariableA, LayoutQueries.DefaultScript));
        Assert.True(LayoutQueries.WouldSubstitute(face, UnicodeScript.Latin, smcp, FontSamples.VariableA));

        using var scratch = new GlyphScratch(face.Data.Environment.CreateAllocator("test"));
        buffer = new GlyphBuffer(FontResourceLimits.Default);
        TextShaper.AddText(buffer, "A");
        TextShaper.Shape(buffer, face, UnicodeScript.Latin, languages: [], isRightToLeft: false, [], isVertical: true, scratch);
        Assert.Equal(expectedVertical, buffer.Info[0].Glyph);
        Assert.True(LayoutQueries.HasVerticalAlternate(face, FontSamples.VariableA));

        buffer = ShapeWith(cache: null, face, "AA");
        Assert.Equal(expectedKerning, buffer.Positions[0].XAdvance - buffer.Positions[1].XAdvance);
        Assert.Equal(expectedKerning, LayoutQueries.GetPairAdjustment(face, ShapingFeature.ToTag("kern"), FontSamples.VariableA, FontSamples.VariableA, LayoutQueries.DefaultScript).First.XAdvance);
    }

    [Fact]
    public void AVerticalAlternateDependsOnTheInstance()
    {
        // The vert feature does nothing to the glyph in the default instance, and substitutes it from the weight 650 on.
        var builder = FontSamples.Variable();
        builder.RawTables["GSUB"] = CreateLayoutTable(
            [0],
            [("vert", [0])],
            [SingleSubstitution(FontSamples.VariableB, FontSamples.VariableC), SingleSubstitution(FontSamples.VariableA, FontSamples.VariableD)],
            CreateFeatureVariations(recordCount: 1, [(0x1000, 0x4000)], new() { [0] = [1] }));
        var face = FontTestSupport.Load(builder).Face;
        Assert.False(LayoutQueries.HasVerticalAlternate(face, FontSamples.VariableA));
        Assert.True(LayoutQueries.HasVerticalAlternate(face, FontSamples.VariableB));

        var instance = face.WithCoordinates([700 << 16, 100 << 16]);
        Assert.True(LayoutQueries.HasVerticalAlternate(instance, FontSamples.VariableA));
        Assert.False(LayoutQueries.HasVerticalAlternate(instance, FontSamples.VariableB));

        // The font has the feature whatever the instance.
        Assert.True(LayoutQueries.HasFeature(face, isPositioning: false, ShapingFeature.ToTag("vert")));
        Assert.True(LayoutQueries.HasFeature(instance, isPositioning: false, ShapingFeature.ToTag("vert")));
    }

    [Fact]
    public void TheKerningOfAPairIsTheOneOfShaping()
    {
        // A lookup that a feature names twice, and that two features of the language system name, moves a pair once.
        var kern = ShapingFeature.ToTag("kern");
        var builder = FontSamples.Boxes();
        builder.RawTables["GPOS"] = CreateLayoutTable([0, 1, 0], [("kern", [0, 0]), ("kern", [0])], [PairAdjustment(FontSamples.BoxA, 1, _ => -50)]);
        var face = FontTestSupport.Load(builder).Face;
        var buffer = ShapeWith(cache: null, face, "AA");
        Assert.Equal(-50, buffer.Positions[0].XAdvance - buffer.Positions[1].XAdvance);
        Assert.Equal(-50, LayoutQueries.GetPairAdjustment(face, kern, FontSamples.BoxA, FontSamples.BoxA, LayoutQueries.DefaultScript).First.XAdvance);

        // The kern feature is in the table, and the language system does not list it: the pairs are the ones of the
        // kerning table of the font.
        builder.RawTables["GPOS"] = CreateLayoutTable([1], [("kern", [0]), ("mark", [0])], [PairAdjustment(FontSamples.BoxA, 1, _ => -50)]);
        face = FontTestSupport.Load(builder).Face;
        buffer = ShapeWith(cache: null, face, "AB");
        Assert.Equal(1024 + 512 - 128 - 50, buffer.Positions[0].XAdvance + buffer.Positions[1].XAdvance);
        Assert.Equal(-128, LayoutQueries.GetPairAdjustment(face, kern, FontSamples.BoxA, FontSamples.BoxB, LayoutQueries.DefaultScript).First.XAdvance);
    }

    [Fact]
    public void TheWorkOfAVerticalAlternateIsLimited()
    {
        // The features name the same lookups: each one is tried once.
        var vert = ("vert", Enumerable.Range(0, 1000).ToArray());
        var lookup = SingleSubstitution(FontSamples.BoxA, FontSamples.BoxB);
        var builder = FontSamples.Boxes();
        builder.RawTables["GSUB"] = CreateLayoutTable([0], [.. Enumerable.Repeat(vert, 60)], [.. Enumerable.Repeat(lookup, 1000)]);
        var face = FontTestSupport.Load(builder).Face;
        Assert.True(LayoutQueries.HasVerticalAlternate(face, FontSamples.BoxA));
        Assert.False(LayoutQueries.HasVerticalAlternate(face, FontSamples.BoxC));

        // More indexes of lookups than a font can need.
        builder.RawTables["GSUB"] = CreateLayoutTable([0], [.. Enumerable.Repeat(vert, 100)], [.. Enumerable.Repeat(lookup, 1000)]);
        face = FontTestSupport.Load(builder).Face;
        Assert.Throws<InvalidFontException>(() => { _ = LayoutQueries.HasVerticalAlternate(face, FontSamples.BoxC); });

        // The subtables of all the lookups are counted together, as in a run.
        var large = SingleSubstitution(FontSamples.BoxA, FontSamples.BoxB, subtableCount: 30000);
        builder.RawTables["GSUB"] = CreateLayoutTable([0, 1], [("vert", [0, 1, 2]), ("smcp", [0, 1, 2])], [large, large, large]);
        face = FontTestSupport.Load(builder).Face;
        var exception = Assert.Throws<InvalidFontException>(() => { _ = LayoutQueries.HasVerticalAlternate(face, FontSamples.BoxC); });
        Assert.Contains("unreasonable amount of work", exception.Message, StringComparison.Ordinal);
        Assert.Throws<InvalidFontException>(() => { _ = LayoutQueries.WouldSubstitute(face, UnicodeScript.Latin, ShapingFeature.ToTag("smcp"), FontSamples.BoxC); });
        Assert.Throws<InvalidFontException>(() => { _ = LayoutQueries.GetSingleSubstitution(face, ShapingFeature.ToTag("smcp"), FontSamples.BoxC, LayoutQueries.DefaultScript); });
    }

    [Fact]
    public void TheGlyphsOfARunAreLimited()
    {
        // The limit is checked when the buffer of a run grows beyond its first size.
        var text = new string('A', 40);
        var buffer = new GlyphBuffer(new FontResourceLimits { MaxTextGlyphs = 40 });
        TextShaper.AddText(buffer, text);
        Assert.Equal(40, buffer.Length);

        buffer = new GlyphBuffer(new FontResourceLimits { MaxTextGlyphs = 39 });
        var exception = Assert.Throws<FontResourceLimitException>(() => TextShaper.AddText(buffer, text));
        Assert.Equal(FontResourceLimitKind.TextGlyphs, exception.Kind);
        Assert.Equal(39, exception.Limit);
        Assert.Equal(40, exception.Requested);
    }

    [Fact]
    public void AnAatStateMachineThatNeverAdvancesIsRefused()
    {
        // A contextual subtable that replaces A by B and B by A without advancing would run without end (MORX-24 of the
        // text-rendering-tests): its work is taken from the budget of the run.
        var classes = new Dictionary<int, int> { [FontSamples.BoxA] = 4, [FontSamples.BoxB] = 5 };
        int[] state = [0, 0, 0, 0, 1, 2];
        int[][] entries = [[0, 0, 0xFFFF, 0xFFFF], [0, 0x4000, 0xFFFF, 0], [0, 0x4000, 0xFFFF, 1]];
        var substitutions = FontAatWriter.WriteSubstitutionTables([new Dictionary<int, int> { [FontSamples.BoxA] = FontSamples.BoxB }, new Dictionary<int, int> { [FontSamples.BoxB] = FontSamples.BoxA }]);
        var table = FontAatWriter.WriteStateTable(classes, 6, [state, state], entries, [substitutions]);
        var font = LoadWithMorx(new FontMorxSubtable(0x20000001, 1, table));

        Assert.Throws<InvalidFontException>(() => { _ = Shape(font, "AB"); });
    }

    [Fact]
    public void AatInsertionsThatMultiplyTheGlyphsAreRefused()
    {
        // Nine subtables that each insert 31 glyphs after every A (MORX-34 of the text-rendering-tests, a billion laughs).
        var classes = new Dictionary<int, int> { [FontSamples.BoxA] = 4 };
        int[] state = [0, 0, 0, 0, 1];
        int[][] entries = [[0, 0, 0xFFFF, 0xFFFF], [0, 31 << 5, 0, 0xFFFF]];
        var table = FontAatWriter.WriteStateTable(classes, 5, [state, state], entries, [FontAatWriter.WriteUInt16Array(Enumerable.Repeat(FontSamples.BoxA, 31))]);
        var font = LoadWithMorx([.. Enumerable.Repeat(new FontMorxSubtable(0x20000005, 1, table), 9)]);

        Assert.Throws<InvalidFontException>(() => { _ = Shape(font, "A"); });
    }

    [Fact]
    public void AnAatRearrangementIsChargedTheGlyphsItMoves()
    {
        // A rearrangement subtable that marks the first A, goes to the B at the end, and rearranges the whole text there
        // without advancing, whatever glyph comes there: each visit moves every glyph, which the budget of the run is
        // charged for (it was charged one operation, so that the text took hours).
        var classes = new Dictionary<int, int> { [FontSamples.BoxA] = 4, [FontSamples.BoxB] = 5 };
        int[] start = [0, 0, 0, 0, 1, 0];
        int[] marked = [0, 0, 0, 0, 2, 3];
        int[] looping = [0, 0, 0, 0, 3, 3];
        int[][] entries = [[0, 0], [2, 0x8000], [2, 0], [3, 0x2000 | 0x4000 | 1]];
        var font = LoadWithMorx(new FontMorxSubtable(0x20000000, 1, FontAatWriter.WriteStateTable(classes, 6, [start, start, marked, looping], entries, [])));

        Assert.Throws<InvalidFontException>(() => { _ = Shape(font, new string('A', 10_000) + "B"); });
    }

    [Fact]
    public void AnAatRearrangementOfEachPairOfALongTextIsApplied()
    {
        // Each A is marked first and the B after it last, and the pair is rearranged: the rearrangements of a long text
        // cost what its pairs cost.
        var classes = new Dictionary<int, int> { [FontSamples.BoxA] = 4, [FontSamples.BoxB] = 5 };
        int[] start = [0, 0, 0, 0, 1, 0];
        int[] marked = [0, 0, 0, 0, 1, 2];
        int[][] entries = [[0, 0], [2, 0x8000], [0, 0x2000 | 1]];
        var font = LoadWithMorx(new FontMorxSubtable(0x20000000, 1, FontAatWriter.WriteStateTable(classes, 6, [start, start, marked], entries, [])));

        var buffer = Shape(font, string.Concat(Enumerable.Repeat("AB", 20_000)));
        Assert.Equal(40_000, buffer.Length);
        for (var i = 0; i < buffer.Length; i += 2)
        {
            Assert.Equal(FontSamples.BoxB, buffer.Info[i].Glyph);
            Assert.Equal(FontSamples.BoxA, buffer.Info[i + 1].Glyph);
            Assert.Equal(i, buffer.Info[i].Cluster);
            Assert.Equal(i, buffer.Info[i + 1].Cluster);
        }
    }

    [Fact]
    public void AatInsertionsAfterEachGlyphOfALongTextAreApplied()
    {
        // Three glyphs inserted after every A: the glyphs after an insertion are not moved at each one.
        var classes = new Dictionary<int, int> { [FontSamples.BoxA] = 4 };
        int[] state = [0, 0, 0, 0, 1];
        int[][] entries = [[0, 0, 0xFFFF, 0xFFFF], [0, 3 << 5, 0, 0xFFFF]];
        var list = FontAatWriter.WriteUInt16Array([FontSamples.BoxB, FontSamples.BoxC, FontSamples.BoxB]);
        var font = LoadWithMorx(new FontMorxSubtable(0x20000005, 1, FontAatWriter.WriteStateTable(classes, 5, [state, state], entries, [list])));

        var buffer = Shape(font, new string('A', 20_000));
        Assert.Equal(80_000, buffer.Length);
        int[] expected = [FontSamples.BoxA, FontSamples.BoxB, FontSamples.BoxC, FontSamples.BoxB];
        for (var i = 0; i < buffer.Length; i++)
        {
            Assert.Equal(expected[i % 4], buffer.Info[i].Glyph);
            Assert.Equal(i / 4, buffer.Info[i].Cluster);
        }
    }

    [Fact]
    public void AatInsertionsAtAMarkBehindTheCurrentGlyphAreChargedTheGlyphsBetween()
    {
        // The first A is marked; at each A after it, a C is inserted before the mark and a B after the A.
        var classes = new Dictionary<int, int> { [FontSamples.BoxA] = 4 };
        int[] start = [0, 0, 0, 0, 1];
        int[] marked = [3, 3, 3, 3, 2];
        int[][] entries = [[0, 0, 0xFFFF, 0xFFFF], [2, 0x8000, 0xFFFF, 0xFFFF], [2, 0x0400 | 1 | (1 << 5), 1, 0], [2, 0, 0xFFFF, 0xFFFF]];
        var list = FontAatWriter.WriteUInt16Array([FontSamples.BoxC, FontSamples.BoxB]);
        var font = LoadWithMorx(new FontMorxSubtable(0x20000005, 1, FontAatWriter.WriteStateTable(classes, 5, [start, start, marked], entries, [list])));

        var buffer = Shape(font, "AAA");
        Assert.Equal("4 4 2 2 3 2 3", string.Join(' ', buffer.Info.ToArray().Select(glyph => glyph.Glyph)));
        Assert.Equal("0 0 0 1 1 2 2", string.Join(' ', buffer.Info.ToArray().Select(glyph => glyph.Cluster)));

        // The insertions go back to the mark and forward to the current glyph: the distance is the font's to choose.
        Assert.Throws<InvalidFontException>(() => { _ = Shape(font, new string('A', 10_000)); });
    }

    [Fact]
    public void AMorxTableWhoseHeaderIsNotUnderstoodIsLeftOut()
    {
        var builder = FontSamples.Boxes();
        builder.KerningPairs.Clear();
        var morx = FontAatWriter.WriteMorx([new FontMorxChain(1, [], [new FontMorxSubtable(0x20000004, 1, FontAatWriter.WriteLookup(new Dictionary<int, int> { [FontSamples.BoxA] = FontSamples.BoxB }))])]);
        morx[1] = 9;
        builder.RawTables["morx"] = morx;

        Assert.Equal("2=0+1024", Format(Shape(FontTestSupport.Load(builder), "A")));

        // A second chain that declares 0x7FFFFFFF subtables, whose sum with those of the first one is negative.
        morx[1] = 2;
        morx[7] = 2;
        builder.RawTables["morx"] = [.. morx, 0, 0, 0, 1, 0, 0, 0, 16, 0, 0, 0, 0, 0x7F, 0xFF, 0xFF, 0xFF];
        var font = FontTestSupport.Load(builder);
        Assert.Null(font.Face.Morx);
        Assert.Equal("2=0+1024", Format(Shape(font, "A")));
    }

    [Fact]
    public void TheFeaturesOfAFeatTableCanShareTheirSettings()
    {
        // 2,000 features that all have the same 60,000 settings: only the types are kept.
        const int Count = 2000;
        const int SettingCount = 60_000;
        var table = new byte[12 + (Count * 12) + (SettingCount * 4)];
        BinaryPrimitives.WriteUInt32BigEndian(table, 0x00010000);
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(4), Count);
        for (var i = 0; i < Count; i++)
        {
            var record = table.AsSpan(12 + (i * 12), 12);
            BinaryPrimitives.WriteUInt16BigEndian(record, (ushort)(i * 2));
            BinaryPrimitives.WriteUInt16BigEndian(record[2..], SettingCount);
            BinaryPrimitives.WriteUInt32BigEndian(record[4..], 12 + (Count * 12));
        }

        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var feat = FeatTable.Read(table);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - allocated, 0, 1_000_000);
        Assert.True(feat.HasFeature(0));
        Assert.True(feat.HasFeature((Count - 1) * 2));
        Assert.False(feat.HasFeature(1));

        // The settings are still checked: a table whose settings are cut is malformed.
        Assert.Throws<InvalidFontException>(() => FeatTable.Read(table.AsSpan(0, table.Length - 1)));
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void TheGlyphsOfABufferStayInOrderWhateverTheEditsAre()
    {
        // Glyphs replaced by more or fewer glyphs, and the components of ligatures removed at once.
        var random = new Random(42);
        var buffer = new GlyphBuffer(FontResourceLimits.Default);
        var expected = new List<int>();
        var next = 0;
        for (var i = 0; i < 20; i++)
        {
            buffer.Add(next, next);
            expected.Add(next++);
        }

        for (var step = 0; step < 2000; step++)
        {
            var index = random.Next(expected.Count + 1);
            if (random.Next(3) == 0 && expected.Count > 4)
            {
                // Removed glyphs at increasing indexes, as the components of a ligature.
                var indexes = Enumerable.Range(0, expected.Count).OrderBy(_ => random.Next()).Take(random.Next(1, 4)).Order().ToArray();
                buffer.Remove(indexes);
                for (var j = indexes.Length - 1; j >= 0; j--)
                {
                    expected.RemoveAt(indexes[j]);
                }
            }
            else
            {
                var oldCount = random.Next(Math.Min(3, expected.Count - Math.Min(index, expected.Count)) + 1);
                var newCount = random.Next(4);
                buffer.Resize(index, oldCount, newCount);
                expected.RemoveRange(index, oldCount);
                for (var j = 0; j < newCount; j++)
                {
                    buffer.Info[index + j].Glyph = next;
                    expected.Insert(index + j, next++);
                }
            }

            Assert.Equal(expected, buffer.Info.ToArray().Select(info => info.Glyph));
        }
    }

    [Fact]
    public void ScriptTagsFollowTheOpenTypeRegistry()
    {
        static string[] Tags(UnicodeScript script)
        {
            Span<uint> tags = stackalloc uint[OpenTypeScript.MaxTagCount];
            var count = OpenTypeScript.GetTags(script, tags);
            return [.. tags[..count].ToArray().Select(FontTags.Format)];
        }

        // The tag of the script, then the default script and the tags fonts use in its place.
        Assert.Equal(new[] { "latn", "DFLT", "dflt", "latn" }, Tags(UnicodeScript.Latin));
        Assert.Equal(new[] { "arab", "DFLT", "dflt", "latn" }, Tags(UnicodeScript.Arabic));
        Assert.Equal(new[] { "DFLT", "dflt", "latn" }, Tags(UnicodeScript.Common));
        Assert.Equal(new[] { "DFLT", "dflt", "latn" }, Tags(UnicodeScript.Inherited));

        // The scripts whose tag is not their ISO 15924 code, and the scripts with several versions of their shaping model.
        Assert.Equal("kana", Tags(UnicodeScript.Hiragana)[0]);
        Assert.Equal("kana", Tags(UnicodeScript.Katakana)[0]);
        Assert.Equal("lao ", Tags(UnicodeScript.Lao)[0]);
        Assert.Equal("nko ", Tags(UnicodeScript.Nko)[0]);
        Assert.Equal("yi  ", Tags(UnicodeScript.Yi)[0]);
        Assert.Equal("vai ", Tags(UnicodeScript.Vai)[0]);
        Assert.Equal(new[] { "dev3", "dev2", "deva", "DFLT", "dflt", "latn" }, Tags(UnicodeScript.Devanagari));
        Assert.Equal(new[] { "mym2", "mymr", "DFLT", "dflt", "latn" }, Tags(UnicodeScript.Myanmar));

        // A script from its ISO 15924 code; the code of Hiragana and Katakana together is the one of Katakana.
        Assert.Equal(UnicodeScript.Latin, OpenTypeScript.FromIso15924(ShapingFeature.ToTag("Latn")));
        Assert.Equal(UnicodeScript.Arabic, OpenTypeScript.FromIso15924(ShapingFeature.ToTag("Arab")));
        Assert.Equal(UnicodeScript.Katakana, OpenTypeScript.FromIso15924(ShapingFeature.ToTag("Hrkt")));
        Assert.Equal(UnicodeScript.Unknown, OpenTypeScript.FromIso15924(ShapingFeature.ToTag("Qaaa")));
    }

    [Theory]
    [InlineData("0628 0633 0645", "init medi fina")]
    [InlineData("0627 0628", "isol isol")]
    [InlineData("0628 0627 0628", "init fina isol")]
    [InlineData("0628 064E 0651 0628", "init . . fina")]
    [InlineData("0628 200C 0628", "isol . isol")]
    [InlineData("0628 200D 0020 200D 0628", "init . . . fina")]
    [InlineData("0628 0640 0628 0020 0640 0627", "init . fina . . fina")]
    [InlineData("0628 200F 0628 061C 0628", "init . medi . fina")]
    [InlineData("0020 0628 0020 0627 0020", ". isol . isol .")]
    [InlineData("0710", "isol")]
    [InlineData("0712 0710", "init fina")]
    [InlineData("0712 0710 0712", "init med2 isol")]
    [InlineData("0715 0710", "isol fin3")]
    [InlineData("072A 0710 0020 0716 0710", "isol fin3 . isol fin3")]
    [InlineData("0717 0710", "isol fin2")]
    [InlineData("0715 0710 0712", "isol isol isol")]
    [InlineData("0710 0710", "isol fin2")]
    [InlineData("0717 0710 0710", "isol isol fin2")]
    [InlineData("0712 0710 0710", "init med2 fin2")]
    [InlineData("0715 0730 0710", "isol . fin3")]
    [InlineData("0717 200C 0710", "isol . isol")]
    public void LettersTakeTheFormTheirNeighborsAskFor(string text, string expected)
    {
        // The joining types are the ones of Unicode: beh, seen and meem join on both sides, alef on its right side
        // only; marks and format characters are transparent, a zero width joiner and a tatweel join on both sides, a
        // zero width non-joiner and a space on none. In Syriac, beth joins on both sides; he, dalath, rish and alaph on
        // their right side only, and an alaph has a form of its own in the middle of a word (med2), at the end of a word
        // after a letter that does not join it (fin2) and after dalath or rish (fin3).
        Assert.Equal(expected, GetForms(ParseCharacters(text), before: [], after: []));
    }

    [Theory]
    [InlineData("", "0628", "", "isol")]
    [InlineData("0628", "0628", "", "fina")]
    [InlineData("", "0628", "0628", "init")]
    [InlineData("0628", "0628", "0628", "medi")]
    [InlineData("064E 0628", "0628", "064E 0628", "medi")]
    [InlineData("0627", "0628", "", "isol")]
    [InlineData("0020", "0628 0627", "", "init fina")]
    [InlineData("0628", "0627", "0628", "fina")]
    public void TheLettersAtTheEndsOfARunJoinTheLettersAroundIt(string before, string text, string after, string expected)
    {
        // The context is the text around the run, from the nearest character: the marks in it are transparent, as in
        // the run, and an alef, which joins on its right side only, does not join the letter after it.
        Assert.Equal(expected, GetForms(ParseCharacters(text), ParseCharacters(before), ParseCharacters(after)));
    }

    [Fact]
    public void JoinedLettersAreUnsafeToBreakBetween()
    {
        var buffer = new GlyphBuffer(FontResourceLimits.Default);
        foreach (var (codePoint, cluster) in ((int, int)[])[(0x0628, 0), (0x0628, 1), (0x0020, 2), (0x0628, 3)])
        {
            buffer.Add(codePoint, cluster);
        }

        ArabicShaper.SetFormMasks(buffer, firstBit: 5);
        Assert.Equal([false, true, false, false], buffer.Info.ToArray().Select(glyph => glyph.IsUnsafeToBreak));
    }

    private static int[] ParseCharacters(string text) => text.Length == 0 ? [] : [.. text.Split(' ').Select(item => int.Parse(item, NumberStyles.HexNumber, CultureInfo.InvariantCulture))];

    private static string GetForms(int[] text, int[] before, int[] after)
    {
        string[] names = ["isol", "fina", "fin2", "fin3", "medi", "med2", "init"];
        var buffer = new GlyphBuffer(FontResourceLimits.Default);
        for (var i = 0; i < text.Length; i++)
        {
            buffer.Add(text[i], i);
        }

        // The context is given from the nearest character
        buffer.SetContext([.. before.Reverse()], after);
        ArabicShaper.SetFormMasks(buffer, firstBit: 5);
        var forms = buffer.Info.ToArray().Select(glyph =>
        {
            var isLetter = UnicodeProperties.GetGeneralCategory(glyph.CodePoint) == UnicodeCategory.OtherLetter;
            var bits = glyph.Mask >> 5;
            return !isLetter ? "." : bits == 0 ? "none" : System.Numerics.BitOperations.IsPow2(bits) ? names[System.Numerics.BitOperations.Log2(bits)] : "several";
        });
        return string.Join(' ', forms);
    }

    [Fact]
    public void TheMarksOfALetterAreInTheOrderTheyAreDrawnIn()
    {
        // A font without layout tables: the glyphs are the characters, in the order shaping gives them.
        var builder = FontSamples.Boxes();
        builder.CharacterMap[0x0628] = FontSamples.BoxA;
        builder.CharacterMap[0x064E] = FontSamples.BoxB;
        builder.CharacterMap[0x0650] = FontSamples.BoxC;
        builder.CharacterMap[0x0651] = FontSamples.TriangleD;
        builder.CharacterMap[0x0654] = FontSamples.FrameE;
        builder.CharacterMap[0x0655] = FontSamples.OverlapF;
        builder.CharacterMap[0x0652] = FontSamples.Boxa;
        var font = FontTestSupport.Load(builder);

        // Arabic: the shadda (class 33) comes before the vowel marks (fatha 30, kasra 32), whatever the order of the
        // text; the canonical order of Unicode puts it after them.
        Assert.Equal("2 5 3", Glyphs(font, "\u0628\u064E\u0651", UnicodeScript.Arabic));
        Assert.Equal("2 5 3", Glyphs(font, "\u0628\u0651\u064E", UnicodeScript.Arabic));
        Assert.Equal("2 5 3 4 8", Glyphs(font, "\u0628\u0652\u0650\u064E\u0651", UnicodeScript.Arabic));

        // The hamza below (class 220) and the hamza above (230) modify the letter: they come first, in that order
        // (Unicode Technical Report #53). Fatha, kasra, shadda, hamza below, hamza above is the canonical order.
        Assert.Equal("2 6 3", Glyphs(font, "\u0628\u064E\u0654", UnicodeScript.Arabic));
        Assert.Equal("2 7 4", Glyphs(font, "\u0628\u0650\u0655", UnicodeScript.Arabic));
        Assert.Equal("2 7 6 5 3 4", Glyphs(font, "\u0628\u0651\u0650\u0655\u064E\u0654", UnicodeScript.Arabic));

        // The marks of two letters are not mixed.
        Assert.Equal("2 5 3 2 6 3", Glyphs(font, "\u0628\u064E\u0651\u0628\u064E\u0654", UnicodeScript.Arabic));
    }

    [Fact]
    public void ALongRunOfModifierMarksIsReorderedAsAShortOne()
    {
        // A letter with thousands of fathas, then as many hamzas below and hamzas above: the hamzas below (7), then the
        // hamzas above (6), come before the fathas (3), each run moved at once.
        const int Count = 20_000;
        var builder = FontSamples.Boxes();
        builder.CharacterMap[0x0628] = FontSamples.BoxA;
        builder.CharacterMap[0x064E] = FontSamples.BoxB;
        builder.CharacterMap[0x0654] = FontSamples.FrameE;
        builder.CharacterMap[0x0655] = FontSamples.OverlapF;
        var font = FontTestSupport.Load(builder);

        var text = "\u0628" + new string('\u064E', Count) + new string('\u0655', Count) + new string('\u0654', Count);
        string[] expected = ["2", .. Enumerable.Repeat("7", Count), .. Enumerable.Repeat("6", Count), .. Enumerable.Repeat("3", Count)];
        Assert.Equal(string.Join(' ', expected), Glyphs(font, text, UnicodeScript.Arabic));
    }

    [Fact]
    public void HebrewPointsAreOrderedAndComposedForAFontThatCannotPlaceThem()
    {
        var builder = FontSamples.Boxes();
        builder.CharacterMap[0x05E9] = FontSamples.BoxA;
        builder.CharacterMap[0x05C1] = FontSamples.BoxB;
        builder.CharacterMap[0x05BC] = FontSamples.BoxC;
        builder.CharacterMap[0x05B7] = FontSamples.TriangleD;
        builder.CharacterMap[0x05B0] = FontSamples.FrameE;
        builder.CharacterMap[0x05BD] = FontSamples.OverlapF;
        var font = FontTestSupport.Load(builder);

        // The dot of the shin, then the dagesh, then the vowel: the order fonts expect. The canonical order of Unicode
        // is the vowel (patah, class 17), the dagesh (21), the dot (24).
        Assert.Equal("2 3 4 5", Glyphs(font, "\u05E9\u05BC\u05C1\u05B7", UnicodeScript.Hebrew));
        Assert.Equal("2 3 4 5", Glyphs(font, "\u05E9\u05B7\u05C1\u05BC", UnicodeScript.Hebrew));

        // A meteg (7) after the two points of a vowel, patah (5) and sheva (6), is drawn between them.
        Assert.Equal("2 5 7 6", Glyphs(font, "\u05E9\u05B7\u05B0\u05BD", UnicodeScript.Hebrew));
        Assert.Equal("2 5 7", Glyphs(font, "\u05E9\u05B7\u05BD", UnicodeScript.Hebrew));

        // A precomposed letter the font does not have is its letter and its points, in the same order.
        Assert.Equal("2 3 4", Glyphs(font, "\uFB2C", UnicodeScript.Hebrew));
        Assert.Equal("2 3 4 5", Glyphs(font, "\uFB2C\u05B7", UnicodeScript.Hebrew));

        // A font that has the precomposed letters and no table to place a point: the letter and its points are drawn
        // with the precomposed letter. Unicode never composes these letters, which is why a text does not have them.
        builder.CharacterMap[0xFB2A] = FontSamples.Boxa;
        builder.CharacterMap[0xFB2C] = FontSamples.ScaledH;
        font = FontTestSupport.Load(builder);
        Assert.Equal("8", Glyphs(font, "\u05E9\u05C1", UnicodeScript.Hebrew));
        Assert.Equal("11", Glyphs(font, "\u05E9\u05BC\u05C1", UnicodeScript.Hebrew));
        Assert.Equal("11 5", Glyphs(font, "\u05E9\u05B7\u05C1\u05BC", UnicodeScript.Hebrew));
        Assert.Equal("8 11", Glyphs(font, "\uFB2A\uFB2C", UnicodeScript.Hebrew));

        // The other scripts do not compose them, and a caller that turns the placement of marks off gets them as a font
        // without that feature does.
        Assert.Equal("2 3", Glyphs(font, "\u05E9\u05C1", UnicodeScript.Latin));
    }

    [Fact]
    public void AStretchingGlyphFillsTheWidthOfTheWordItEncloses()
    {
        // In the order the glyphs are drawn in, from left to right: the letters of a word, then the parts of the glyph
        // that encloses it, the mark that precedes the word in the text. B (512 units) is a part drawn once, C (768)
        // a part that repeats.
        static GlyphBuffer Create(int letters)
        {
            var buffer = new GlyphBuffer(FontResourceLimits.Default);
            for (var i = 0; i < letters; i++)
            {
                buffer.Add(0x0712, letters - i);
                buffer.Info[i].Glyph = FontSamples.BoxA;
                buffer.Info[i].Category = UnicodeCategory.OtherLetter;
            }

            foreach (var (glyph, data) in new[] { (FontSamples.BoxB, ArabicShaper.StretchFixed), (FontSamples.BoxC, ArabicShaper.StretchRepeating), (FontSamples.BoxB, ArabicShaper.StretchFixed) })
            {
                buffer.Add(0x070F, 0);
                buffer.Info[^1].Glyph = glyph;
                buffer.Info[^1].ShaperData = data;
            }

            buffer.CreatePositions();
            for (var i = 0; i < buffer.Length; i++)
            {
                buffer.Positions[i].XAdvance = i < letters ? 1024 : 0;
            }

            return buffer;
        }

        // Two letters, 2048 units: the parts drawn once take 1024 of them, and the repeating part, 768 units wide,
        // fills the 1024 that remain with two copies that overlap by 512. From the end of the word: B at -512, C at
        // -1280 and -1536, B at -2048, the start of the word.
        var buffer = Create(letters: 2);
        ArabicShaper.ApplyStretching(buffer, Boxes.Face);
        Assert.Equal("2=2+1024|2=1+1024|3=0@-2048,0+0|4=0@-1536,0+0|4=0@-1280,0+0|3=0@-512,0+0", Format(buffer));

        // The width of the whole word chooses the parts: a text cut in it, or before it, would give others.
        Assert.Equal([true, true, false, false, false, false], buffer.Info.ToArray().Select(glyph => glyph.IsUnsafeToBreak));

        // Five letters, 5120 units: 4096 remain, which six copies fill (five would leave 256 units empty); they
        // overlap by (6 x 768 - 4096) / 5 = 102 units each, the division rounded down: each copy is 666 units after the
        // one before it, and the glyph is 2 units wider than the word.
        buffer = Create(letters: 5);
        ArabicShaper.ApplyStretching(buffer, Boxes.Face);
        Assert.Equal(
            "2=5+1024|2=4+1024|2=3+1024|2=2+1024|2=1+1024|3=0@-5122,0+0|4=0@-4610,0+0|4=0@-3944,0+0|4=0@-3278,0+0|4=0@-2612,0+0|4=0@-1946,0+0|4=0@-1280,0+0|3=0@-512,0+0",
            Format(buffer));

        // No letter: the parts are drawn once. The glyph is 2304 units wide and half of the 1024 units the parts drawn
        // once lack are left after it.
        buffer = Create(letters: 0);
        ArabicShaper.ApplyStretching(buffer, Boxes.Face);
        Assert.Equal("3=0@-2304,0+0|4=0@-1792,0+0|3=0@-1024,0+0", Format(buffer));
    }

    [Fact]
    public void ManyStretchingGlyphsAreEachStretchedAsIfAlone()
    {
        // Thousands of the words of five letters of the test above, each with its stretching glyph: the glyphs grow
        // once, and each word gets the six copies of the repeating part it gets alone.
        const int Count = 5_000;
        var buffer = new GlyphBuffer(FontResourceLimits.Default);
        for (var word = 0; word < Count; word++)
        {
            for (var i = 0; i < 5; i++)
            {
                buffer.Add(0x0712, 0);
                buffer.Info[^1].Glyph = FontSamples.BoxA;
                buffer.Info[^1].Category = UnicodeCategory.OtherLetter;
            }

            foreach (var (glyph, data) in new[] { (FontSamples.BoxB, ArabicShaper.StretchFixed), (FontSamples.BoxC, ArabicShaper.StretchRepeating), (FontSamples.BoxB, ArabicShaper.StretchFixed) })
            {
                buffer.Add(0x070F, 0);
                buffer.Info[^1].Glyph = glyph;
                buffer.Info[^1].ShaperData = data;
            }
        }

        buffer.CreatePositions();
        for (var i = 0; i < buffer.Length; i++)
        {
            buffer.Positions[i].XAdvance = buffer.Info[i].CodePoint == 0x0712 ? 1024 : 0;
        }

        ArabicShaper.ApplyStretching(buffer, Boxes.Face);
        const string Word = "2=0+1024|2=0+1024|2=0+1024|2=0+1024|2=0+1024|3=0@-5122,0+0|4=0@-4610,0+0|4=0@-3944,0+0|4=0@-3278,0+0|4=0@-2612,0+0|4=0@-1946,0+0|4=0@-1280,0+0|3=0@-512,0+0";
        Assert.Equal(string.Join('|', Enumerable.Repeat(Word, Count)), Format(buffer));
    }

    [Fact]
    public void TheRingOfASaraAmGoesBeforeTheMarksAboveItsConsonant()
    {
        // Thai: ko kai (2), mai ek (3), nikhahit (4), sara aa (5), sara u (6), sara i (7), phinthu (8). The font does not
        // have the sara am itself, which is always drawn with the nikhahit and the sara aa.
        var builder = FontSamples.Boxes();
        builder.CharacterMap[0x0E01] = FontSamples.BoxA;
        builder.CharacterMap[0x0E48] = FontSamples.BoxB;
        builder.CharacterMap[0x0E4D] = FontSamples.BoxC;
        builder.CharacterMap[0x0E32] = FontSamples.TriangleD;
        builder.CharacterMap[0x0E38] = FontSamples.FrameE;
        builder.CharacterMap[0x0E34] = FontSamples.OverlapF;
        builder.CharacterMap[0x0E3A] = FontSamples.Boxa;
        builder.CharacterMap[0x0E81] = FontSamples.BoxA;
        builder.CharacterMap[0x0EC8] = FontSamples.BoxB;
        builder.CharacterMap[0x0ECD] = FontSamples.BoxC;
        builder.CharacterMap[0x0EB2] = FontSamples.TriangleD;
        var font = FontTestSupport.Load(builder);

        // The two parts belong to the cluster of the consonant.
        Assert.Equal("2=0 4=0 5=0", Clusters(font, "\u0E01\u0E33", UnicodeScript.Thai));
        Assert.Equal("4=0 5=0", Clusters(font, "\u0E33", UnicodeScript.Thai));
        Assert.Equal("2=0 4=0 5=0 4=0 5=0", Clusters(font, "\u0E01\u0E33\u0E33", UnicodeScript.Thai));

        // A tone mark, or a vowel above, is typed before the sara am: the ring is drawn under it, on the consonant.
        Assert.Equal("2=0 4=0 3=0 5=0", Clusters(font, "\u0E01\u0E48\u0E33", UnicodeScript.Thai));
        Assert.Equal("2=0 4=0 7=0 3=0 5=0", Clusters(font, "\u0E01\u0E34\u0E48\u0E33", UnicodeScript.Thai));

        // A vowel below is not above the consonant: the ring stays after it.
        Assert.Equal("2=0 6=0 4=0 3=0 5=0", Clusters(font, "\u0E01\u0E38\u0E48\u0E33", UnicodeScript.Thai));
        Assert.Equal("2=0 6=0 3=0 4=0 5=0", Clusters(font, "\u0E01\u0E48\u0E38\u0E33", UnicodeScript.Thai));

        // The vowel below is closer to the consonant than the phinthu, which Unicode orders first.
        Assert.Equal("2=0 6=0 8=0", Clusters(font, "\u0E01\u0E3A\u0E38", UnicodeScript.Thai));
        Assert.Equal("2=0 6=0 8=0", Clusters(font, "\u0E01\u0E38\u0E3A", UnicodeScript.Thai));

        // Lao has the same vowel; the other scripts leave these characters alone.
        Assert.Equal("2=0 4=0 3=0 5=0", Clusters(font, "\u0E81\u0EC8\u0EB3", UnicodeScript.Lao));
        Assert.Equal("2=0 3=0 0=2", Clusters(font, "\u0E01\u0E48\u0E33", UnicodeScript.Latin));
    }

    [Fact]
    public void LettersOfHangulAreComposedIntoTheSyllablesTheFontHas()
    {
        // A leading consonant (2), a vowel (3), a trailing consonant (4), the syllables they make without (5) and with
        // (6) the trailing consonant, a tone mark (7, with a width), the dotted circle (8) and a leading consonant of
        // Old Hangul (11), which no syllable character includes.
        var builder = FontSamples.Boxes();
        builder.CharacterMap[0x1100] = FontSamples.BoxA;
        builder.CharacterMap[0x1161] = FontSamples.BoxB;
        builder.CharacterMap[0x11A8] = FontSamples.BoxC;
        builder.CharacterMap[0xAC00] = FontSamples.TriangleD;
        builder.CharacterMap[0xAC01] = FontSamples.FrameE;
        builder.CharacterMap[0x302E] = FontSamples.OverlapF;
        builder.CharacterMap[0x25CC] = FontSamples.Boxa;
        builder.CharacterMap[0x1113] = FontSamples.ScaledH;
        var font = FontTestSupport.Load(builder);

        Assert.Equal("5=0", Clusters(font, "\u1100\u1161", UnicodeScript.Hangul));
        Assert.Equal("6=0", Clusters(font, "\u1100\u1161\u11A8", UnicodeScript.Hangul));
        Assert.Equal("6=0", Clusters(font, "\uAC00\u11A8", UnicodeScript.Hangul));
        Assert.Equal("5=0 6=1 5=2", Clusters(font, "\uAC00\uAC01\u1100\u1161", UnicodeScript.Hangul));

        // Letters that do not make a block stay letters: two leading consonants, a vowel after a complete syllable, a
        // letter of Old Hangul (whose block is one cluster), a zero width joiner between two letters.
        Assert.Equal("2=0 5=1", Clusters(font, "\u1100\u1100\u1161", UnicodeScript.Hangul));
        Assert.Equal("6=0 3=1 4=2", Clusters(font, "\uAC01\u1161\u11A8", UnicodeScript.Hangul));
        Assert.Equal("11=0 3=0 4=0", Clusters(font, "\u1113\u1161\u11A8", UnicodeScript.Hangul));
        Assert.Equal("2=0 1=0 3=2", Clusters(font, "\u1100\u200D\u1161", UnicodeScript.Hangul));

        // A tone mark is written after its syllable and drawn before it; without a syllable, it is shown with a dotted
        // circle, where the syllable would be.
        Assert.Equal("7=0 5=0", Clusters(font, "\uAC00\u302E", UnicodeScript.Hangul));
        Assert.Equal("7=0 6=0", Clusters(font, "\u1100\u1161\u11A8\u302E", UnicodeScript.Hangul));
        Assert.Equal("7=0 8=0", Clusters(font, "\u302E", UnicodeScript.Hangul));
        Assert.Equal("2=0 7=0 8=0", Clusters(font, "\u1100\u302E", UnicodeScript.Hangul));

        // A font without the syllable of a block draws it with its letters, however the text has it.
        builder.CharacterMap.Remove(0xAC01);
        font = FontTestSupport.Load(builder);
        Assert.Equal("2=0 3=0 4=0", Clusters(font, "\u1100\u1161\u11A8", UnicodeScript.Hangul));
        Assert.Equal("2=0 3=0 4=0", Clusters(font, "\uAC01", UnicodeScript.Hangul));
        Assert.Equal("2=0 3=0 4=0", Clusters(font, "\uAC00\u11A8", UnicodeScript.Hangul));
        Assert.Equal("5=0", Clusters(font, "\u1100\u1161", UnicodeScript.Hangul));

        // A tone mark without width is a mark the font places: it stays after its syllable, and its circle is before it.
        builder.CharacterMap[0x302E] = FontSamples.AcuteMark;
        font = FontTestSupport.Load(builder);
        Assert.Equal("5=0 9=0", Clusters(font, "\uAC00\u302E", UnicodeScript.Hangul));
        Assert.Equal("8=0 9=0", Clusters(font, "\u302E", UnicodeScript.Hangul));

        // The other scripts do not compose letters.
        Assert.Equal("2=0 3=1", Clusters(font, "\u1100\u1161", UnicodeScript.Latin));
    }

    [Theory]
    [InlineData("A", "A", 1)]
    [InlineData("A", "B", 0)]
    [InlineData("A B", "A B C", 2)]
    [InlineData("A B? C", "A C", 2)]
    [InlineData("A B? C", "A B C", 3)]
    [InlineData("A B? C", "A B B C", 0)]
    [InlineData("A (B | C)* A", "A B C C B A A", 6)]
    [InlineData("A (B | C)* A", "A A", 2)]
    [InlineData("A B*", "A B B B C", 4)]
    [InlineData("A B+", "A C", 0)]
    [InlineData("A B{1,2}", "A B B B", 3)]
    [InlineData("A B{0,2} C", "A B B B C", 0)]
    [InlineData("A B{2,3} C", "A B B B C", 5)]
    [InlineData("A pair*", "A B C B C B", 5)]
    [InlineData("A pair{0,1} B", "A B C B", 4)]
    [InlineData("A | A B | A B C", "A B C", 3)]
    [InlineData("(A | A B) C?", "A B", 2)]
    [InlineData("A? B?", "C", 0)]
    public void ASyllablePatternMatchesTheLongestSequence(string pattern, string text, int expected)
    {
        // The categories A, B and C are the values 1, 2 and 3; "pair" is the pattern "B C".
        var categories = new Dictionary<string, ulong>(StringComparer.Ordinal) { ["A"] = 1UL << 1, ["B"] = 1UL << 2, ["C"] = 1UL << 3 };
        var patterns = new Dictionary<string, string>(StringComparer.Ordinal) { ["pair"] = "B C" };
        var compiled = SyllablePattern.Compile(pattern, categories, patterns);
        var info = text.Split(' ').Select(name => new GlyphInfo { SyllableCategory = (byte)(name[0] - 'A' + 1) }).ToArray();
        Assert.Equal(expected, compiled.Match(info, 0));
    }

    [Theory]
    [InlineData("0915", "C1")]
    [InlineData("0915 093F 0915 093F", "C2 C2")]
    [InlineData("0915 094D 0937 093F", "C4")]
    [InlineData("0915 094D 0937 094D 0924 094D 0930 093F 0902", "C9")]
    [InlineData("0930 094D 0915 093F", "C4")]
    [InlineData("0915 093C 094D 200D 0937", "C5")]
    [InlineData("0915 094D 200C 0937", "C3 C1")]
    [InlineData("0915 094D", "C2")]
    [InlineData("0915 0902 0903 0951 0952", "C5")]
    [InlineData("0905 0902", "V2")]
    [InlineData("0930 094D 0907", "V3")]
    [InlineData("0905 094D 0915", "V3")]
    [InlineData("00A0 093F", "S2")]
    [InlineData("25CC 094D 0930", "S3")]
    [InlineData("093D 0902", "Y2")]
    [InlineData("093F", "B1")]
    [InlineData("094D 0915", "B2")]
    [InlineData("0915 093E 093E", "C3")]
    [InlineData("0915 0902 093E", "C2 B1")]
    [InlineData("0915 0902 0902 0902", "C3 B1")]
    [InlineData("0915 093C 093C 093C", "C3 B1")]
    [InlineData("0041 0915 0020 0964", "O1 C1 O1 O1")]
    [InlineData("0A15 0A02 0A40", "C3")]
    [InlineData("0A15 0A02 0A3E", "C2 B1")]
    [InlineData("0D4E 0D15 0D3F", "C3")]
    public void AnIndicTextIsCutIntoSyllables(string text, string expected)
    {
        // The patterns of the specifications: a consonant syllable (C) is consonants joined by halants, with their
        // nuktas and joiners, then vowel signs, then modifiers and Vedic signs; a vowel syllable (V) starts with a vowel
        // letter; a stand-alone cluster (S) with a generic base; a symbol (Y) is a sign that stands by itself; what
        // has no base is a broken cluster (B), and the rest is not Indic (O). Each syllable is given with its length.
        var info = ParseCodePoints(text);
        IndicShaper.FindSyllables(info);
        Assert.Equal(expected, FormatSyllables(info, "CVSYBO"));
    }

    [Theory]
    [InlineData(UnicodeScript.Devanagari, "0915 093F", "093F 0915")]
    [InlineData(UnicodeScript.Devanagari, "0915 094D 0937 093F", "0915 094D 093F 0937")]
    [InlineData(UnicodeScript.Devanagari, "0915 094D 200D 0937 093F", "093F 0915 094D 200D 0937")]
    [InlineData(UnicodeScript.Devanagari, "0915 094D 0937 094D 0924 093F", "0915 094D 0937 094D 093F 0924")]
    [InlineData(UnicodeScript.Devanagari, "0915 0902 0941", "0915 0902 25CC 0941")]
    [InlineData(UnicodeScript.Devanagari, "0915 093F 093C", "093F 093C 0915")]
    [InlineData(UnicodeScript.Devanagari, "093F", "093F 25CC")]
    [InlineData(UnicodeScript.Devanagari, "0902 0915", "25CC 0902 0915")]
    [InlineData(UnicodeScript.Bengali, "0995 09C7 09BE", "09C7 0995 09BE")]
    [InlineData(UnicodeScript.Bengali, "0995 09CD 09A4 09C7 09BE", "0995 09CD 09C7 09A4 09BE")]
    [InlineData(UnicodeScript.Tamil, "0B95 0BC6 0BBE", "0BC6 0B95 0BBE")]
    [InlineData(UnicodeScript.Tamil, "0B95 0BCD 0BB7 0BC6", "0B95 0BCD 0BC6 0BB7")]
    [InlineData(UnicodeScript.Oriya, "0B15 0B40 0B01", "0B15 0B01 0B40")]
    [InlineData(UnicodeScript.Telugu, "0C15 0C4D 0C15 0C3F", "0C15 0C4D 0C15 0C3F")]
    [InlineData(UnicodeScript.Malayalam, "0D15 0D4D 0D15 0D46", "0D15 0D4D 0D46 0D15")]
    public void TheCharactersOfAnIndicSyllableAreReordered(UnicodeScript script, string text, string expected)
    {
        // A font without any feature of the model: no consonant has a half form, a form below or after the base, or a
        // reph, so the base is the last consonant and the halants stay visible. What is left is the reordering of the
        // specifications: a vowel sign drawn before the syllable goes before it, then next to the base, after the last
        // visible halant (unless a zero width joiner follows that halant, which asks for a half form the sign stays
        // in front of); a nukta stays with what it follows; a vowel sign after a modifier is not of the syllable, and
        // a syllable without base gets a dotted circle; the candrabindu of Oriya is before the vowel signs.
        var codePoints = text.Split(' ').Select(item => int.Parse(item, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToArray();
        var builder = FontSamples.Boxes();
        foreach (var codePoint in codePoints.Append(0x25CC).Append(script == UnicodeScript.Devanagari ? 0x094D : 0))
        {
            builder.CharacterMap[codePoint] = FontSamples.BoxA;
        }

        var font = FontTestSupport.Load(builder);
        var buffer = new GlyphBuffer(FontResourceLimits.Default);
        foreach (var codePoint in codePoints)
        {
            buffer.Add(codePoint, 0);
            buffer.Info[^1].Mask = 1;
        }

        IndicShaper.FindSyllables(buffer.Info);
        var shaper = new IndicShaper(font.Face, script, ShapingFeature.ToTag("xxx2"), firstBit: 5, digests: null, _ => []);
        shaper.ReorderBeforeBasicForms(buffer);
        shaper.ReorderAfterBasicForms(buffer);
        Assert.Equal(expected, string.Join(' ', buffer.Info.ToArray().Select(glyph => glyph.CodePoint.ToString("X4", CultureInfo.InvariantCulture))));
    }

    [Theory]
    [InlineData("1780", "C1")]
    [InlineData("1780 17D2 1798 17C2", "C4")]
    [InlineData("179F 17D2 178F 17D2 179A 17B8", "C6")]
    [InlineData("1780 17D2", "C2")]
    [InlineData("179F 17CA 17B8", "C3")]
    [InlineData("1780 200C 17CA 17B7", "C4")]
    [InlineData("1780 17BB 17C6", "C3")]
    [InlineData("1780 17B6 17C6", "C3")]
    [InlineData("1780 17C7 17B6", "C2 B1")]
    [InlineData("1780 17C1 17C1", "C2 B1")]
    [InlineData("17A5 17C6", "C2")]
    [InlineData("25CC 17C1", "C2")]
    [InlineData("00A0 17B7", "C2")]
    [InlineData("17C1", "B1")]
    [InlineData("17D2 1780", "B2")]
    [InlineData("0041 1780 0020 17D4", "O1 C1 O1 O1")]
    public void AKhmerTextIsCutIntoSyllables(string text, string expected)
    {
        // "Cons + {COENG + (Cons | IndV)} + [PreV | BlwV] + [RegShift] + [AbvV] + {AbvS} + [PstV] + [PstS]": a
        // consonant, an independent vowel or a generic base (C), subscripts written with the coeng, a register
        // shifter, one vowel of each place and the signs, those drawn after the syllable last. What has no base is a
        // broken cluster (B) and the rest is not Khmer (O).
        var info = ParseCodePoints(text);
        KhmerShaper.FindSyllables(info);
        Assert.Equal(expected, FormatSyllables(info, "CBO"));
    }

    [Theory]
    [InlineData("1780 17B8", "1780 17B8")]
    [InlineData("1780 17C1", "17C1 1780")]
    [InlineData("1780 17D2 1780 17C2", "17C2 1780 17D2 1780")]
    [InlineData("1780 17D2 179A", "17D2 179A 1780")]
    [InlineData("1780 17D2 1798 17D2 179A 17C1", "17C1 17D2 179A 1780 17D2 1798")]
    [InlineData("17C1", "17C1 25CC")]
    [InlineData("17D2 1780", "25CC 17D2 1780")]
    public void TheCharactersOfAKhmerSyllableAreReordered(string text, string expected)
    {
        // A vowel drawn before the syllable goes to its start, and so does the subscript ro with its coeng, whatever
        // subscripts are written before it; a syllable without base gets a dotted circle.
        var buffer = CreateBuffer(text, out var font);
        KhmerShaper.FindSyllables(buffer.Info);
        KhmerShaper.Reorder(buffer, font.Face, firstBit: 5, hasCfar: false);
        Assert.Equal(expected, FormatCodePoints(buffer));
    }

    [Theory]
    [InlineData(0x17BE)]
    [InlineData(0x17BF)]
    [InlineData(0x17C0)]
    [InlineData(0x17C4)]
    [InlineData(0x17C5)]
    public void AKhmerVowelWithTwoPartsIsDrawnWithTheVowelBeforeTheSyllable(int vowel)
    {
        // The part on the left is the vowel e; the vowel itself follows the consonant, for a feature of the font to
        // turn it into the part that remains.
        var builder = FontSamples.Boxes();
        builder.CharacterMap[0x1780] = FontSamples.BoxA;
        builder.CharacterMap[vowel] = FontSamples.BoxA;
        builder.CharacterMap[0x17C1] = FontSamples.BoxB;
        var font = FontTestSupport.Load(builder);

        Assert.Equal($"{FontSamples.BoxB}=0 {FontSamples.BoxA}=0 {FontSamples.BoxA}=0", Clusters(font, char.ConvertFromUtf32(0x1780) + char.ConvertFromUtf32(vowel), UnicodeScript.Khmer));
    }

    [Theory]
    [InlineData("1000", "C1")]
    [InlineData("1019 103C 1014 103A", "C2 C2")]
    [InlineData("1004 103A 1039 1002 101C", "C4 C1")]
    [InlineData("1000 1039 1000 1031", "C4")]
    [InlineData("1000 103B 103D 103E 1031 102D 102F 1036 1037 1038", "C10")]
    [InlineData("1000 102C 1038", "C3")]
    [InlineData("1000 103B 103B", "C2 B1")]
    [InlineData("1040 102D", "C2")]
    [InlineData("25CC 1031", "C2")]
    [InlineData("1000 FE00 1031", "C3")]
    [InlineData("1000 200D", "C2")]
    [InlineData("200D 1031", "O1 B1")]
    [InlineData("1031", "B1")]
    [InlineData("1039 1000", "B2")]
    [InlineData("0041 1000 0020 002E", "O1 C1 O1 O1")]
    public void AMyanmarTextIsCutIntoSyllables(string text, string expected)
    {
        // A syllable (C) is an optional kinzi (nga, asat, stacker), a base, the consonants stacked under it, the
        // medials in their order (ya, ra, wa, ha), the vowels (before, above, below), the anusvara, the dot below,
        // the vowels after the base and the tones. What has no base is a broken cluster (B) and the rest is not
        // Myanmar (O); a joiner does not start a syllable.
        var info = ParseCodePoints(text);
        MyanmarShaper.FindSyllables(info);
        Assert.Equal(expected, FormatSyllables(info, "CBO"));
    }

    [Theory]
    [InlineData("1000 102D", "1000 102D")]
    [InlineData("1000 1031", "1031 1000")]
    [InlineData("1000 103C", "103C 1000")]
    [InlineData("1000 103C 1031", "1031 103C 1000")]
    [InlineData("1000 1039 1000 1031", "1031 1000 1039 1000")]
    [InlineData("1004 103A 1039 1000", "1000 1004 103A 1039")]
    [InlineData("1004 103A 1039 1000 103C 1031", "1031 103C 1000 1004 103A 1039")]
    [InlineData("1000 102F 1036", "1000 1036 102F")]
    [InlineData("1000 1036 102F", "1000 1036 25CC 102F")]
    [InlineData("1031", "1031 25CC")]
    public void TheCharactersOfAMyanmarSyllableAreReordered(string text, string expected)
    {
        // The vowel e and the medial ra are drawn on the left of the base, the vowel first; the kinzi is written
        // before the base and drawn above it, so it goes after it; an anusvara written after a vowel below is put
        // before it, and a vowel below written after an anusvara is not of its syllable; a syllable without base gets a
        // dotted circle.
        var buffer = CreateBuffer(text, out var font);
        MyanmarShaper.FindSyllables(buffer.Info);
        MyanmarShaper.Reorder(buffer, font.Face);
        Assert.Equal(expected, FormatCodePoints(buffer));
    }

    [Theory]
    [InlineData("A98F", "S1")]
    [InlineData("A98F A9C0 A98F", "S3")]
    [InlineData("A98F A9C0", "S2")]
    [InlineData("A98F A9BF A9BA A9B6 A981", "S5")]
    [InlineData("A98F A9B6 A9BA", "S2 B1")]
    [InlineData("A98F A983 A981", "S2 B1")]
    [InlineData("A9BA", "B1")]
    [InlineData("A98F 200C A98F", "S2 S1")]
    [InlineData("A98F 200C A9B6", "S3")]
    [InlineData("A98F 200D A9B6", "S3")]
    [InlineData("A98F 034F A9B6", "S3")]
    [InlineData("0020 A9B6", "Y2")]
    [InlineData("0041 A98F", "Y1 S1")]
    [InlineData("2060 A9B6", "O1 B1")]
    [InlineData("A9D1 A9D2", "S1 S1")]
    [InlineData("11052", "N1")]
    [InlineData("11052 1107F 11052", "N3")]
    [InlineData("11052 1107F", "J2")]
    [InlineData("0D9A 0DCA 0DBB", "S3")]
    [InlineData("0D9A 0DD9 0DCA", "S3")]
    [InlineData("1A20 1A60 1A20", "S3")]
    [InlineData("1A20 1A60", "K2")]
    [InlineData("1A20 1A63 1A60 1A20", "S4")]
    [InlineData("11F12 11F42", "V2")]
    [InlineData("11F12 11F42 11F12", "S3")]
    [InlineData("11F02 11F12", "S2")]
    [InlineData("11F02", "B1")]
    [InlineData("111C2 11191", "S2")]
    [InlineData("111C2 2022", "S2")]
    [InlineData("13000", "H1")]
    [InlineData("13000 13430 13001", "H3")]
    [InlineData("00B2", "O1")]
    [InlineData("A98F 00B2", "S2")]
    public void AUniversalModelTextIsCutIntoClusters(string text, string expected)
    {
        // The cluster schemas of the specification of the universal shaping engine. A standard cluster (S) is a base,
        // consonants joined to it by a halant, one medial consonant, the vowels, the vowel modifiers and the final
        // consonants of each place in the order before, above, below, after; it can end with a halant. A cluster
        // that ends with an invisible stacker is a virama terminated cluster (V), with the sakot of Tai Tham a sakot
        // terminated one (K). Numbers joined by a number joiner are a numeral cluster (N), which is number-joiner
        // terminated (J) when it ends with the joiner. A symbol, a space or a letter of another script with the marks
        // that follow it is a symbol cluster (Y); hieroglyphs with their joiners a hieroglyph cluster (H). Marks
        // without a base are a broken cluster (B), and what is of no cluster is alone (O). The zero width joiner and
        // the combining grapheme joiner are of the cluster they are in; a zero width non-joiner ends a cluster,
        // unless a mark follows it.
        var info = ParseCodePoints(text);
        foreach (ref var glyph in info.AsSpan())
        {
            glyph.Category = UnicodeProperties.GetGeneralCategory(glyph.CodePoint);
        }

        UniversalShaper.FindSyllables(info);
        Assert.Equal(expected, FormatSyllables(info, "VKSJNYHBO"));
    }

    [Theory]
    [InlineData("A98F A9B6", "A98F A9B6")]
    [InlineData("A98F A9BA", "A9BA A98F")]
    [InlineData("A98F A9C0 A98F A9BA", "A98F A9C0 A9BA A98F")]
    [InlineData("0020 A9BA", "A9BA 0020")]
    [InlineData("A9BA", "A9BA 25CC")]
    [InlineData("11F02 11F12", "11F12 11F02")]
    [InlineData("11F02 11F12 11F36", "11F12 11F02 11F36")]
    [InlineData("11F02 11F12 11F42 11F12", "11F12 11F02 11F42 11F12")]
    [InlineData("11F02", "25CC 11F02")]
    public void TheGlyphsOfAUniversalModelClusterAreReordered(string text, string expected)
    {
        // "Glyph reordering": a vowel drawn before the base goes to the start of the cluster, or after the last halant
        // that no feature replaced ("reordering components do not reorder past an explicit virama"); a repha goes
        // after the base, before what follows it; a cluster without base gets a dotted circle, after its repha.
        var buffer = CreateBuffer(text, out var font);
        foreach (ref var glyph in buffer.Info)
        {
            glyph.Category = UnicodeProperties.GetGeneralCategory(glyph.CodePoint);
        }

        UniversalShaper.FindSyllables(buffer.Info);
        UniversalShaper.Reorder(buffer, font.Face);
        Assert.Equal(expected, FormatCodePoints(buffer));
    }

    [Theory]
    [InlineData(UnicodeScript.Devanagari, "0915 0902 0941")]
    [InlineData(UnicodeScript.Devanagari, "0915 093F 093C 0902 0941")]
    [InlineData(UnicodeScript.Malayalam, "0D15 0D4E 0D3F")]
    [InlineData(UnicodeScript.Khmer, "1780 17C1 17C1")]
    [InlineData(UnicodeScript.Myanmar, "1000 1036 102F")]
    [InlineData(UnicodeScript.Javanese, "A98F A9B6 A9BA")]
    [InlineData(UnicodeScript.Kawi, "11F12 11F02 11F36")]
    public void ManyBrokenSyllablesGetTheDottedCirclesOfOne(UnicodeScript script, string text)
    {
        // Thousands of copies of a text with a syllable without base: the circles are counted, the glyphs grow once
        // and each syllable is moved once. Each copy gets the glyphs it gets alone, with its clusters, the masks of
        // its glyphs and the numbers of its syllables, which come back after fifteen.
        const int Count = 5_000;
        var unit = ReorderSyllables(script, text, count: 1);
        var unitLength = ParseCodePoints(text).Length;
        var syllables = 1;
        for (var i = 1; i < unit.Length; i++)
        {
            syllables += unit[i].Syllable != unit[i - 1].Syllable ? 1 : 0;
        }

        Assert.Contains(unit, glyph => glyph.CodePoint == 0x25CC);
        var expected = new List<GlyphInfo>();
        for (var copy = 0; copy < Count; copy++)
        {
            foreach (var glyph in unit)
            {
                var serial = ((((copy * syllables) + (glyph.Syllable >> 4) - 1) % 15) + 1) << 4;
                expected.Add(glyph with { Cluster = glyph.Cluster + (copy * unitLength), Syllable = (byte)(serial | (glyph.Syllable & 0x0F)) });
            }
        }

        Assert.Equal(FormatSyllableGlyphs(expected), FormatSyllableGlyphs(ReorderSyllables(script, text, Count)));
    }

    [Theory]
    [InlineData(UnicodeScript.Devanagari, "0905 093E", "0905 25CC 093E")]
    [InlineData(UnicodeScript.Devanagari, "0930 094D 0907", "0930 094D 25CC 0907")]
    [InlineData(UnicodeScript.Gujarati, "0A85 0AC5 0ABE", "0A85 25CC 0AC5 0ABE")]
    public void ManyVowelSequencesAreSeparatedAsOne(UnicodeScript script, string text, string expected)
    {
        // Thousands of copies of a sequence of vowels that looks like another vowel: the circles are counted, the
        // glyphs grow once and each glyph is moved once. A circle is in the cluster of the glyph after it, and the
        // character after it does not start another sequence (Gujarati).
        const int Count = 20_000;
        var codePoints = ParseCodePoints(text);
        var buffer = new GlyphBuffer(FontResourceLimits.Default);
        for (var copy = 0; copy < Count; copy++)
        {
            foreach (var item in codePoints)
            {
                buffer.Add(item.CodePoint, buffer.Length);
            }
        }

        IndicShaper.SeparateVowelSequences(buffer, script);

        var expectedGlyphs = new List<string>();
        var cluster = 0;
        for (var copy = 0; copy < Count; copy++)
        {
            foreach (var item in ParseCodePoints(expected))
            {
                expectedGlyphs.Add(string.Create(CultureInfo.InvariantCulture, $"{item.CodePoint:X4}={(item.CodePoint == 0x25CC ? cluster : cluster++)}"));
            }
        }

        Assert.Equal(string.Join(' ', expectedGlyphs), string.Join(' ', buffer.Info.ToArray().Select(glyph => string.Create(CultureInfo.InvariantCulture, $"{glyph.CodePoint:X4}={glyph.Cluster}"))));
    }

    [Theory]
    [InlineData("Indic", "0915", "200D")]
    [InlineData("Indic", "0915", "200C")]
    [InlineData("Indic", "0915", "094D 200D")]
    [InlineData("Indic", "", "200C 093F")]
    [InlineData("Khmer", "1780", "200C")]
    [InlineData("Khmer", "1780", "17D2 200D")]
    [InlineData("Myanmar", "1000", "200D")]
    [InlineData("Myanmar", "1000", "1039 1000 103A")]
    [InlineData("Universal", "", "13437")]
    [InlineData("Universal", "A98F", "005B")]
    [InlineData("Universal", "A98F", "200C 034F")]
    [InlineData("Universal", "0D9A", "0DD9")]
    public void ALongRunIsCutIntoTheSyllablesTheMatchesFromEachSyllableFind(string model, string prefix, string repeated)
    {
        // A pattern that loops on characters without matching (joiners after a consonant, the format controls of the
        // hieroglyphs before a hieroglyph) reads from each character to the end of the run; once the matches have read
        // a few times the text, the matches are found from its end instead, and give the same syllables.
        var text = ParseCodePoints(string.Join(' ', Enumerable.Repeat(repeated, 3000).Prepend(prefix).Where(part => part.Length > 0)));
        var expected = FindSyllables(model, text, maxSteps: long.MaxValue);
        Assert.Equal(expected, FindSyllables(model, text, maxSteps: -1));
        Assert.Equal(expected, FindSyllables(model, text, maxSteps: 0));
        Assert.Equal(expected, FindSyllables(model, text, maxSteps: 5000));
    }

    [Theory]
    [InlineData("Indic", "0915 0930 0905 093F 0940 094D 093C 0902 0903 0951 200C 200D 00A0 25CC 093D 0964 0041 0A15 0A02 0D4E")]
    [InlineData("Khmer", "1780 179A 17A5 17D2 17C1 17B6 17B7 17BB 17C6 17C7 17CA 200C 200D 25CC 00A0 17D4 0041 17D9")]
    [InlineData("Myanmar", "1000 1004 1019 1031 102D 102F 1036 1037 1038 1039 103A 103B 103C 103D 103E 102C 1040 FE00 200C 200D 25CC 0041")]
    [InlineData("Universal", "A98F A9C0 A9BF A9BA A9B6 A981 A983 200C 200D 034F 0020 0041 2060 11052 1107F 0D9A 0DD9 0DCA 1A60 13000 13430 13437 005B 00B2")]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void ARandomTextIsCutIntoTheSyllablesTheMatchesFromEachSyllableFind(string model, string characters)
    {
        var alphabet = ParseCodePoints(characters);
        var random = new Random(model.Length);
        for (var iteration = 0; iteration < 100; iteration++)
        {
            var text = Enumerable.Range(0, random.Next(1, 200)).Select(_ => alphabet[random.Next(alphabet.Length)]).ToArray();
            var expected = FindSyllables(model, text, maxSteps: long.MaxValue);
            Assert.Equal(expected, FindSyllables(model, text, maxSteps: -1));
            Assert.Equal(expected, FindSyllables(model, text, maxSteps: 0));
            Assert.Equal(expected, FindSyllables(model, text, maxSteps: random.Next(400)));
        }
    }

    [Fact]
    public void AVeryLongRunThatNoSyllableMatchesIsCutIntoSyllables()
    {
        // A consonant and its joiner, then joiners that are not of a syllable; brackets that are each a cluster.
        var indic = ParseCodePoints("0915 " + string.Join(' ', Enumerable.Repeat("200D", 200_000)));
        IndicShaper.FindSyllables(indic);
        Assert.Equal("C2 " + string.Join(' ', Enumerable.Repeat("O1", 199_999)), FormatSyllables(indic, "CVSYBO"));

        var universal = ParseCodePoints(string.Join(' ', Enumerable.Repeat("13437", 200_000)));
        UniversalShaper.FindSyllables(universal);
        Assert.Equal(string.Join(' ', Enumerable.Repeat("Y1", 200_000)), FormatSyllables(universal, "VKSJNYHBO"));
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void TheGlyphsDrawnBeforeTheBaseOfAUniversalClusterMoveAsWhenTheyMoveOneAtATime()
    {
        // The base, a vowel drawn before it (or the second glyph a substitution made for one, which does not move), a
        // vowel drawn after it; the clusters of a run do not decrease, the others are in any order, or in runs of a
        // cluster that a merge takes beyond the range.
        var vowel = ParseCodePoints("0DD9");
        UniversalShaper.FindSyllables(vowel);
        var preBase = vowel[0].SyllableCategory;
        var random = new Random(20261215);
        for (var iteration = 0; iteration < 1000; iteration++)
        {
            var length = iteration == 0 ? 4000 : random.Next(1, 40);
            var buffer = new GlyphBuffer(FontResourceLimits.Default);
            var cluster = 0;
            for (var i = 0; i < length; i++)
            {
                cluster = (iteration % 4) switch { 1 => random.Next(6), 2 => random.Next(4) == 0 ? random.Next(4) : cluster, _ => cluster + random.Next(2) };
                buffer.Add(random.Next(3) switch { 0 => 0x0D9A, 1 => 0x0DD9, _ => 0x0DCF }, cluster);
            }

            UniversalShaper.FindSyllables(buffer.Info);
            foreach (ref var glyph in buffer.Info)
            {
                glyph.LigatureComponent = (byte)(random.Next(5) == 0 ? 1 : 0);
            }

            var first = iteration == 0 ? 0 : random.Next(length);
            var end = iteration == 0 ? length : random.Next(first, length + 1);
            var expected = Copy(buffer);
            for (var i = first + 1; i < end; i++)
            {
                if (expected.Info[i].SyllableCategory == preBase && expected.Info[i].LigatureComponent == 0)
                {
                    expected.MergeClusters(first, i + 1);
                    var moved = expected.Info[i];
                    expected.Info[first..i].CopyTo(expected.Info[(first + 1)..]);
                    expected.Info[first] = moved;
                }
            }

            UniversalShaper.MovePreBaseGlyphs(buffer, first, end);
            Assert.Equal(FormatGlyphs(expected), FormatGlyphs(buffer));
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void TheGlyphsOfAMyanmarSyllableAreSortedAsWhenTheyMoveOneAtATime()
    {
        // Each glyph in its turn goes before the glyphs that have a later place, and merges their clusters first; the
        // clusters of a run do not decrease, the others are in any order, or in runs of a cluster that a merge takes
        // beyond the range.
        var random = new Random(20261216);
        for (var iteration = 0; iteration < 1000; iteration++)
        {
            var length = iteration == 0 ? 4000 : random.Next(1, 40);
            var places = random.Next(1, 15);
            var buffer = new GlyphBuffer(FontResourceLimits.Default);
            var cluster = 0;
            for (var i = 0; i < length; i++)
            {
                cluster = (iteration % 4) switch { 1 => random.Next(6), 2 => random.Next(4) == 0 ? random.Next(4) : cluster, _ => cluster + random.Next(2) };
                buffer.Add(0x1000 + i, cluster);
                buffer.Info[i].SyllablePosition = (byte)random.Next(places);
            }

            var start = iteration == 0 ? 0 : random.Next(length);
            var end = iteration == 0 ? length : random.Next(start, length + 1);
            var expected = Copy(buffer);
            var info = expected.Info;
            for (var i = start + 1; i < end; i++)
            {
                var j = i;
                while (j > start && info[j - 1].SyllablePosition > info[i].SyllablePosition)
                {
                    j--;
                }

                if (j == i)
                    continue;

                expected.MergeClusters(j, i + 1);
                var moved = info[i];
                info[j..i].CopyTo(info[(j + 1)..]);
                info[j] = moved;
            }

            MyanmarShaper.SortByPosition(buffer, start, end);
            Assert.Equal(FormatGlyphs(expected), FormatGlyphs(buffer));
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void TheGlyphsOfAKhmerSyllableMoveToItsStartAsWhenTheyMoveOneAtATime()
    {
        // Each subscript ro, with its coeng, and each vowel drawn before the syllable goes to the start and merges the
        // clusters it passes; the clusters of a run do not decrease, the others are in any order, or in runs of a cluster
        // that a merge takes beyond the range.
        const int FirstBit = 5;
        var kinds = ParseCodePoints("1780 17D2 179A 17C1 17B6 17D2 179A");
        KhmerShaper.FindSyllables(kinds);
        var (coeng, ro, vowel) = (kinds[1].SyllableCategory, kinds[2].SyllableCategory, kinds[3].SyllableCategory);
        Assert.True(KhmerShaper.Plan.TryGet(ShapingFeature.ToTag("pref"), out _, out var pref));
        Assert.True(KhmerShaper.Plan.TryGet(ShapingFeature.ToTag("cfar"), out _, out var cfar));
        var random = new Random(20261222);
        for (var iteration = 0; iteration < 2000; iteration++)
        {
            var length = iteration == 0 ? 3000 : random.Next(1, 40);
            var buffer = new GlyphBuffer(FontResourceLimits.Default);
            var cluster = 0;
            for (var i = 0; i < length; i++)
            {
                cluster = (iteration % 4) switch { 1 => random.Next(6), 2 => random.Next(4) == 0 ? random.Next(4) : cluster, _ => cluster + random.Next(2) };
                var kind = kinds[random.Next(kinds.Length)];
                buffer.Add(0x1000 + i, cluster);
                buffer.Info[i].SyllableCategory = kind.SyllableCategory;
            }

            var hasCfar = random.Next(2) == 0;
            var start = iteration == 0 ? 0 : random.Next(length);
            var end = iteration == 0 ? length : random.Next(start, length + 1);
            var expected = Copy(buffer);
            var info = expected.Info;
            var subscripts = 0;
            for (var i = start + 1; i < end; i++)
            {
                if (info[i].SyllableCategory == coeng && subscripts <= 2 && i + 1 < end)
                {
                    subscripts++;
                    if (info[i + 1].SyllableCategory != ro)
                        continue;

                    info[i].Mask |= 1u << (FirstBit + pref);
                    info[i + 1].Mask |= 1u << (FirstBit + pref);
                    expected.MergeClusters(start, i + 2);
                    var pair = info[i..(i + 2)].ToArray();
                    info[start..i].CopyTo(info[(start + 2)..]);
                    pair.CopyTo(info[start..]);
                    foreach (ref var following in info[(i + 2)..end])
                    {
                        following.Mask |= hasCfar ? 1u << (FirstBit + cfar) : 0;
                    }

                    subscripts = 2;
                }
                else if (info[i].SyllableCategory == vowel)
                {
                    expected.MergeClusters(start, i + 1);
                    var moved = info[i];
                    info[start..i].CopyTo(info[(start + 1)..]);
                    info[start] = moved;
                }
            }

            KhmerShaper.MoveToStart(buffer, start, end, FirstBit, hasCfar);
            Assert.Equal(FormatGlyphs(expected), FormatGlyphs(buffer));
            Assert.Equal(expected.Info.ToArray().Select(glyph => glyph.Mask), buffer.Info.ToArray().Select(glyph => glyph.Mask));
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void TheMatrasOfAnIndicSyllableMoveAsWhenTheyMoveOneAtATime()
    {
        // The last matra drawn before the syllable goes to the new position and each one before it to the place before,
        // and each one merges what follows it up to the base. The glyph at the new position, a halant, has a cluster
        // before those of the matras and of the base; otherwise, the matras are moved one at a time.
        var random = new Random(20261217);
        for (var iteration = 0; iteration < 1000; iteration++)
        {
            var length = iteration == 0 ? 4000 : random.Next(3, 40);
            var buffer = new GlyphBuffer(FontResourceLimits.Default);
            for (var i = 0; i < length; i++)
            {
                buffer.Add(0x0900 + i, (iteration % 4) switch { 0 => i, 2 => (i / 5 % 3) + 1, 3 => 1, _ => random.Next(8) + 1 });
                buffer.Info[i].SyllablePosition = random.Next(2) == 0 ? IndicCategories.PreMatra : (byte)random.Next(IndicCategories.End);
            }

            var start = iteration == 0 ? 0 : random.Next(length - 2);
            var newPosition = iteration == 0 ? length / 2 : random.Next(start + 1, length - 1);
            var limit = iteration == 0 ? length : random.Next(newPosition + 2, length + 1);
            buffer.Info[newPosition].SyllablePosition = IndicCategories.PreConsonant;
            if (iteration % 4 == 1)
            {
                buffer.Info[newPosition].Cluster = 0;
            }

            var expected = Copy(buffer);
            var info = expected.Info;
            for (int i = newPosition, position = newPosition; i > start; i--)
            {
                if (info[i - 1].SyllablePosition != IndicCategories.PreMatra)
                    continue;

                var matra = info[i - 1];
                info[i..(position + 1)].CopyTo(info[(i - 1)..]);
                info[position] = matra;
                expected.MergeClusters(position, limit);
                position--;
            }

            IndicShaper.MovePreBaseMatras(buffer, start, newPosition, limit);
            Assert.Equal(FormatGlyphs(expected), FormatGlyphs(buffer));
        }
    }

    [Fact]
    public void ALongSyllableIsReordered()
    {
        // A consonant followed by many vowels drawn before it, or by many consonants joined by halants and then such
        // vowels: the vowels go before the base, or after the last halant.
        var sinhala = CreateBuffer("0D9A " + string.Join(' ', Enumerable.Repeat("0DD9", 50_000)), out var font);
        foreach (ref var glyph in sinhala.Info)
        {
            glyph.Category = UnicodeProperties.GetGeneralCategory(glyph.CodePoint);
        }

        UniversalShaper.FindSyllables(sinhala.Info);
        UniversalShaper.Reorder(sinhala, font.Face);
        Assert.Equal(string.Join(' ', Enumerable.Repeat("0DD9", 50_000).Append("0D9A")), FormatCodePoints(sinhala));

        var myanmar = CreateBuffer("1000 " + string.Join(' ', Enumerable.Repeat("1039 1000", 10_000)) + " " + string.Join(' ', Enumerable.Repeat("1031", 10_000)), out font);
        MyanmarShaper.FindSyllables(myanmar.Info);
        MyanmarShaper.Reorder(myanmar, font.Face);
        Assert.Equal(string.Join(' ', Enumerable.Repeat("1031", 10_000).Append("1000").Concat(Enumerable.Repeat("1039 1000", 10_000))), FormatCodePoints(myanmar));

        var devanagari = CreateBuffer("0915 " + string.Join(' ', Enumerable.Repeat("094D 0915", 10_000)) + " " + string.Join(' ', Enumerable.Repeat("093F", 10_000)), out font);
        IndicShaper.FindSyllables(devanagari.Info);
        var shaper = new IndicShaper(font.Face, UnicodeScript.Devanagari, ShapingFeature.ToTag("dev2"), firstBit: 5, digests: null, _ => []);
        shaper.ReorderBeforeBasicForms(devanagari);
        shaper.ReorderAfterBasicForms(devanagari);
        Assert.Equal("0915 " + string.Join(' ', Enumerable.Repeat("094D 0915", 9_999)) + " 094D " + string.Join(' ', Enumerable.Repeat("093F", 10_000)) + " 0915", FormatCodePoints(devanagari));

        // Each subscript ro goes to the start of the syllable with its coeng.
        var khmer = CreateBuffer("1780 " + string.Join(' ', Enumerable.Repeat("17D2 179A", 50_000)), out font);
        KhmerShaper.FindSyllables(khmer.Info);
        KhmerShaper.Reorder(khmer, font.Face, firstBit: 5, hasCfar: true);
        Assert.Equal(string.Join(' ', Enumerable.Repeat("17D2 179A", 50_000).Append("1780")), FormatCodePoints(khmer));
    }

    [Theory]
    [InlineData("noto-sans-khmer/NotoSansKhmer-Regular.ttf", UnicodeScript.Khmer, "\u17D2\u179A")]
    [InlineData("noto-sans-myanmar/NotoSansMyanmar-Regular.ttf", UnicodeScript.Myanmar, "\u1000\u1039")]
    public void ALongSyllableIsShapedInATimeInProportionWithItsLength(string file, UnicodeScript script, string text)
    {
        // One syllable of 64,000 characters, whose glyphs move to its start or merge with the cluster before them, one
        // after the other: none of them goes back over the syllable.
        const int Count = 32_000;
        var face = Font.Load(FixtureRoot.GetDirectory() / "fonts" / file).Face;
        var buffer = new GlyphBuffer(FontResourceLimits.Default);
        TextShaper.AddText(buffer, string.Concat(Enumerable.Repeat(text, Count)));
        TextShaper.Shape(buffer, face, script, languages: [], isRightToLeft: false, features: []);
        Assert.True(buffer.Length >= Count);
        Assert.DoesNotContain(buffer.Info.ToArray(), glyph => glyph.Cluster != 0);
    }

    [Fact]
    public void TheHalantsOfALongTextWithoutBaseFollowTheLastGlyphThatIsNotAMatraBeforeTheBase()
    {
        // The font has no dotted circle: the matras drawn before the base and the halants have none. Each halant takes the
        // place of the glyph before it that is not such a matra, however far it is.
        const int Count = 40_000;
        var builder = FontSamples.Boxes();
        builder.CharacterMap[0x093F] = FontSamples.BoxA;
        builder.CharacterMap[0x094D] = FontSamples.BoxB;
        var font = FontTestSupport.Load(builder);
        var buffer = new GlyphBuffer(FontResourceLimits.Default);
        TextShaper.AddText(buffer, string.Concat(Enumerable.Repeat("\u093F\u094D", Count)));
        TextShaper.Shape(buffer, font.Face, UnicodeScript.Devanagari, languages: [], isRightToLeft: false, features: []);
        Assert.Equal(2 * Count, buffer.Length);
        Assert.Equal(Count, buffer.Info.ToArray().Count(glyph => glyph.Glyph == FontSamples.BoxA));
    }

    [Theory]

    // A language has the tag the registry of OpenType gives for its ISO 639 code, whatever the case of the subtags and
    // the form of the code; the region and the script say nothing of most languages.
    [InlineData("sr", "SRB ")]
    [InlineData("SR-cyrl-rs", "SRB ")]
    [InlineData("srp", "SRB ")]
    [InlineData("tr", "TRK ")]
    [InlineData("fr-CA", "FRA ")]
    [InlineData("de-CH-1901", "DEU ")]

    // A code that several tags have: the tag of fewer languages first (Irish, then Irish Traditional, which is also
    // Old Irish; Navajo, then the Athapaskan languages).
    [InlineData("ga", "IRI ,IRT ")]
    [InlineData("nv", "NAV ,ATH ")]
    [InlineData("ko", "KOR ,KOH ")]

    // The tags of a written form are used when the language tag asks for the form.
    [InlineData("el", "ELL ")]
    [InlineData("el-polyton", "PGR ,ELL ")]
    [InlineData("ka", "KAT ")]
    [InlineData("ka-Geok", "KGE ,KAT ")]
    [InlineData("syr", "SYR ")]
    [InlineData("syr-Syrj", "SYRJ,SYR ")]
    [InlineData("syc-Syre", "SYRE,SYR ")]
    [InlineData("und-fonipa", "IPPH")]
    [InlineData("en-fonipa", "IPPH,ENG ")]
    [InlineData("fi-fonupa", "UPPH,FIN ")]

    // Chinese: the script, or else the region, chooses.
    [InlineData("zh", "ZHS ")]
    [InlineData("zh-Hans", "ZHS ")]
    [InlineData("zh-SG", "ZHS ")]
    [InlineData("zh-Hant", "ZHT ")]
    [InlineData("zh-TW", "ZHT ")]
    [InlineData("zh-HK", "ZHH ,ZHT ")]
    [InlineData("zh-Hant-MO", "ZHTM,ZHH ,ZHT ")]
    [InlineData("zh-Hans-HK", "ZHS ")]
    [InlineData("zh-Bopo", "ZHP ")]
    [InlineData("cmn", "ZHS ")]
    [InlineData("cmn-Hant", "ZHT ")]
    [InlineData("zh-cmn-Hant", "ZHT ")]
    [InlineData("yue", "ZHH ,ZHT ")]
    [InlineData("zh-yue", "ZHH ,ZHT ")]
    [InlineData("yue-Hans", "ZHS ")]
    [InlineData("lzh", "ZHT ")]

    // A language of a macrolanguage also has the tags of the macrolanguage; a deprecated subtag has the tags of the
    // subtag that replaces it.
    [InlineData("arb", "ARA ")]
    [InlineData("ary", "MOR ,ARA ")]
    [InlineData("zsm", "MLY ")]
    [InlineData("id", "IND ,MLY ")]
    [InlineData("in", "IND ,MLY ")]
    [InlineData("iw", "IWR ")]
    [InlineData("mo", "MOL ,ROM ")]
    [InlineData("ro-MD", "MOL ,ROM ")]
    [InlineData("ro", "ROM ")]
    [InlineData("no", "NOR ")]
    [InlineData("nn", "NYN ")]

    // No tag: an undetermined language, private use, a language that is not an ISO 639 code, a code the registry lacks.
    [InlineData("und", "")]
    [InlineData("x-klingon", "")]
    [InlineData("en-x-zh", "ENG ")]
    [InlineData("english", "")]
    [InlineData("zxx", "")]
    [InlineData("sh", "")]
    public void ALanguageTagGivesTheLanguageSystemTagsOfTheRegistry(string language, string expected)
    {
        Assert.True(OpenTypeLanguage.IsWellFormed(language));
        Assert.Equal(expected, string.Join(',', OpenTypeLanguage.GetTags(language).Select(FormatTag)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("-")]
    [InlineData("en-")]
    [InlineData("-en")]
    [InlineData("en--US")]
    [InlineData("en_US")]
    [InlineData("1en")]
    [InlineData("abcdefghi")]
    [InlineData("en-abcdefghi")]
    [InlineData("fr\u00E9")]
    [InlineData("en US")]
    public void ALanguageTagIsMadeOfSubtagsOfLettersAndDigits(string language)
    {
        Assert.False(OpenTypeLanguage.IsWellFormed(language));
    }

    [Fact]
    public void EveryCodeOfTheRegistryGivesItsTag()
    {
        // A second reading of the registry (FontSamples.LanguageSystemRegistry) against the table of the library. The
        // tags of a written form are given by a subtag, not by the code alone.
        string[] forms = ["SYRE", "SYRJ", "SYRN", "PGR ", "KGE ", "ZHH ", "ZHP ", "ZHT ", "ZHTM"];
        var codeCount = 0;
        foreach (var item in FontSamples.LanguageSystemRegistry.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = item.Split(':');
            var tag = parts[0].TrimEnd('!').PadRight(4);
            if (parts.Length == 1 || forms.Contains(tag))
                continue;

            foreach (var code in parts[1].Split(','))
            {
                Assert.Contains(tag, OpenTypeLanguage.GetTags(code).Select(FormatTag));
                codeCount++;
            }
        }

        Assert.Equal(1107, codeCount);
    }

    [Fact]
    public void TheMarksOfAFontWithoutPositioningTableArePlacedFromTheShapesOfTheGlyphs()
    {
        // The font draws every mark at one place: the rectangle (-250, 800)-(-150, 900). A is (100, 0)-(700, 700), with
        // an advance of 1000: a mark is placed in the advance, from 0 to 1000, and on the ink, from 0 to 700. The gap
        // is a sixteenth of the em, 62 units.
        var font = FontTestSupport.Load(FontSamples.Marks());

        // Above: centered, its left at 450, so drawn from 700, which is 300 before the pen. It would stand at 762; the
        // font draws it at 800, and it is brought down by half of the 38 units.
        Assert.Equal("2=0+1000|8=0@-300,-19+0", Format(Shape(font, "A\u0300")));

        // Below: its top 62 units under the baseline. Attached below: its top on the baseline.
        Assert.Equal("2=0+1000|13=0@-300,-962+0", Format(Shape(font, "A\u0316")));
        Assert.Equal("2=0+1000|12=0@-300,-900+0", Format(Shape(font, "A\u0321")));

        // On the right, its right at the end of the advance; on the left, its left at the origin; a double mark, in
        // the middle of the end of the advance.
        Assert.Equal("2=0+1000|10=0@150,-19+0", Format(Shape(font, "A\u0315")));
        Assert.Equal("2=0+1000|18=0@-750,-962+0", Format(Shape(font, "A\u302A")));
        Assert.Equal("2=0+1000|17=0@200,-19+0|2=2+1000", Format(Shape(font, "A\u0361A")));

        // A class without place of its own (an overlay): centered, at its height.
        Assert.Equal("2=0+1000|14=0@-300,0+0", Format(Shape(font, "A\u0334")));

        // The marks of a class stack, 62 units from each other: the second one above is at 881 + 62; another class
        // starts from the letter again.
        Assert.Equal("2=0+1000|8=0@-300,-19+0|8=0@-300,143+0", Format(Shape(font, "A\u0300\u0300")));
        Assert.Equal("2=0+1000|13=0@-300,-962+0|13=0@-300,-1124+0|8=0@-300,-19+0", Format(Shape(font, "A\u0300\u0316\u0316")));

        // A mark below that the font draws lower than 62 units under the letter stays there, and the next one hangs
        // under it: 62 units under its bottom, -300. A mark above that the font draws lower is brought up.
        var low = font.Face.MapCodePoint(0x0317);
        Assert.Equal($"2=0+1000|{low}=0@-300,0+0|13=0@-300,-1262+0", Format(Shape(font, "A\u0317\u0316")));
        Assert.Equal($"2=0+1000|{font.Face.MapCodePoint(0x0302)}=0@-300,42+0", Format(Shape(font, "A\u0302")));

        // A mark without letter before it, and the marks of Thai, are left where the font draws them.
        Assert.Equal("8=0+0|2=1+1000", Format(Shape(font, "\u0300A")));
        var buffer = new GlyphBuffer(FontResourceLimits.Default);
        TextShaper.AddText(buffer, "\u0E01\u0E48");
        TextShaper.Shape(buffer, font.Face, UnicodeScript.Thai, languages: [], isRightToLeft: false, []);
        Assert.Equal((0, 0), (buffer.Positions[1].XOffset, buffer.Positions[1].YOffset));

        // From right to left, a mark is drawn before its letter, from the same pen: the Hebrew alef has an advance of
        // 600, and the sheva goes under the middle of it.
        buffer = new GlyphBuffer(FontResourceLimits.Default);
        TextShaper.AddText(buffer, "\u05D0\u05B0");
        TextShaper.Shape(buffer, font.Face, UnicodeScript.Hebrew, languages: [], isRightToLeft: true, []);
        Assert.Equal(font.Face.MapCodePoint(0x05B0), buffer.Info[0].Glyph);
        Assert.Equal((500, -962, 0), (buffer.Positions[0].XOffset, buffer.Positions[0].YOffset, buffer.Positions[0].XAdvance));
        Assert.Equal((0, 600), (buffer.Positions[1].XOffset, buffer.Positions[1].XAdvance));
    }

    [Fact]
    public void TheOutlinesOfTheMarksOfAFontWithoutPositioningTableAreDecodedOnceForARun()
    {
        // The marks are placed from the outlines of the glyphs: a run decodes each one once, and all of them share the
        // budget of one glyph. The grave accent is made of forty rectangles.
        var builder = FontSamples.Marks();
        var rectangle = builder.AddGlyph(FontGlyph.Rectangle(0, -250, 800, -150, 900));
        var accent = builder.AddGlyph(FontGlyph.Composite(0, [.. Enumerable.Range(0, 40).Select(_ => new FontComponent { GlyphId = rectangle })]), 0x0300);
        var font = FontTestSupport.Load(builder);
        var expected = Format(Shape(font, "A" + new string('\u0300', 100)));
        Assert.StartsWith($"2=0+1000|{accent}=0@-300,-19+0|{accent}=0@-300,143+0|", expected);

        var cost = GetCost(font.Face, font.Face.MapCodePoint('A')) + GetCost(font.Face, accent);
        Assert.Equal(expected, Format(Shape(Load(cost), "A" + new string('\u0300', 100))));
        Assert.Equal(expected + "|1=101+250|" + expected.Replace("=0", "=102", StringComparison.Ordinal), Format(Shape(Load(cost), "A" + new string('\u0300', 100) + " A" + new string('\u0300', 100))));
        Assert.Throws<FontResourceLimitException>(() => Shape(Load(cost - 1), "A\u0300"));

        // A glyph that has only a variation selector after it has nothing to place: its outline is not decoded.
        Assert.Equal("2=0+1000|1=0+0", Format(Shape(Load(1), "A\uFE00")));

        Font Load(long complexity) => FontTestSupport.Load(builder, new FontLoadOptions { Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxGlyphComplexity = complexity } } });

        static long GetCost(FontFace face, int glyph)
        {
            using var scratch = new GlyphScratch(face.Data.Environment.CreateAllocator("test"));
            var budget = new GlyphBudget(face.Data.Limits);
            face.DecodeOutline(glyph, new GlyphBoundsSink(), scratch, ref budget);
            return budget.Used;
        }
    }

    [Fact]
    public void TheLettersOfAnArabicFontWithoutSubstitutionTableTakeTheirPresentationForms()
    {
        // The font has the letters and their presentation forms as characters, and no substitution table. The glyphs
        // are given from right to left.
        var font = FontTestSupport.Load(FontSamples.ArabicForms());
        int Glyph(int character) => font.Face.MapCodePoint(character);
        string Shaped(string text)
        {
            var buffer = new GlyphBuffer(FontResourceLimits.Default);
            TextShaper.AddText(buffer, text);
            TextShaper.Shape(buffer, font.Face, UnicodeScript.Arabic, languages: [], isRightToLeft: true, []);
            return string.Join(' ', buffer.Info.ToArray().Select(glyph => glyph.Glyph));
        }

        // Beh alone, then three of them: isolated (U+FE8F); final (U+FE90), medial (U+FE92), initial (U+FE91).
        Assert.Equal($"{Glyph(0xFE8F)}", Shaped("\u0628"));
        Assert.Equal($"{Glyph(0xFE90)} {Glyph(0xFE92)} {Glyph(0xFE91)}", Shaped("\u0628\u0628\u0628"));

        // Alef only joins the letter before it: beh initial then alef final; alef isolated then beh isolated.
        Assert.Equal($"{Glyph(0xFE8E)} {Glyph(0xFE91)}", Shaped("\u0628\u0627"));
        Assert.Equal($"{Glyph(0xFE8F)} {Glyph(0xFE8D)}", Shaped("\u0627\u0628"));

        // A letter that does not join, the hamza, keeps its glyph; a letter of the block Arabic Presentation Forms-A.
        Assert.Equal($"{Glyph(0xFE8F)} {Glyph(0x0621)}", Shaped("\u0621\u0628"));
        Assert.Equal($"{Glyph(0xFB57)} {Glyph(0xFB59)} {Glyph(0xFB58)}", Shaped("\u067E\u067E\u067E"));

        // Lam and alef are their ligature: isolated (U+FEFB), final after a letter that joins (U+FEFC), with the alef
        // with madda (U+FEF5). A mark between the two letters follows the ligature in the text, and is drawn first.
        Assert.Equal($"{Glyph(0xFEFB)}", Shaped("\u0644\u0627"));
        Assert.Equal($"{Glyph(0xFEFC)} {Glyph(0xFE91)}", Shaped("\u0628\u0644\u0627"));
        Assert.Equal($"{Glyph(0xFEF5)}", Shaped("\u0644\u0622"));
        Assert.Equal($"{Glyph(0x064E)} {Glyph(0xFEFB)}", Shaped("\u0644\u064E\u0627"));

        // A zero width joiner between them is passed over, and is drawn as nothing after the ligature; a zero width
        // non-joiner keeps the two letters apart, each in its isolated form.
        Assert.Equal($"{Glyph(' ')} {Glyph(0xFEFB)}", Shaped("\u0644\u200D\u0627"));
        Assert.Equal($"{Glyph(0xFE8D)} {Glyph(' ')} {Glyph(0xFEDD)}", Shaped("\u0644\u200C\u0627"));

        // The other ligatures the font has as characters are not forms a text needs: yeh with hamza and jeem.
        Assert.Equal($"{Glyph(0xFE9E)} {Glyph(0xFE8B)}", Shaped("\u0626\u062C"));

        // A font without the character of a form draws the letter with its own glyph.
        var builder = FontSamples.ArabicForms();
        builder.CharacterMap.Remove(0xFE92);
        builder.CharacterMap.Remove(0xFEFB);
        font = FontTestSupport.Load(builder);
        Assert.Equal($"{Glyph(0xFE90)} {Glyph(0x0628)} {Glyph(0xFE91)}", Shaped("\u0628\u0628\u0628"));
        Assert.Equal($"{Glyph(0xFE8E)} {Glyph(0xFEDF)}", Shaped("\u0644\u0627"));
    }

    [Fact]
    public void LongTextsOfLigaturesAndJoinersTakeTheFormsOfShortOnes()
    {
        // Thousands of lams and alefs, with a mark between them or not, and runs of thousands of joiners: the alefs of
        // the ligatures are removed together once the forms are found, and a run of joiners is passed over once, from
        // the lam before it. The glyphs are given from right to left.
        const int Count = 20_000;
        var font = FontTestSupport.Load(FontSamples.ArabicForms());
        int Glyph(int character) => font.Face.MapCodePoint(character);
        string Shaped(string text)
        {
            var buffer = new GlyphBuffer(FontResourceLimits.Default);
            TextShaper.AddText(buffer, text);
            TextShaper.Shape(buffer, font.Face, UnicodeScript.Arabic, languages: [], isRightToLeft: true, []);
            return string.Join(' ', buffer.Info.ToArray().Select(glyph => string.Create(CultureInfo.InvariantCulture, $"{glyph.Glyph}={glyph.Cluster}")));
        }

        string Repeated(int count, Func<int, string> glyphs) => string.Join(' ', Enumerable.Range(0, count).Reverse().Select(glyphs));

        Assert.Equal(Repeated(Count, i => $"{Glyph(0xFEFB)}={2 * i}"), Shaped(string.Concat(Enumerable.Repeat("\u0644\u0627", Count))));
        Assert.Equal(Repeated(Count, i => $"{Glyph(0x064E)}={3 * i} {Glyph(0xFEFB)}={3 * i}"), Shaped(string.Concat(Enumerable.Repeat("\u0644\u064E\u0627", Count))));
        Assert.Equal(
            $"{Repeated(Count, _ => $"{Glyph(' ')}=0")} {Glyph(0xFEFB)}=0",
            Shaped("\u0644" + new string('\u200D', Count) + "\u0627"));
        Assert.Equal(
            $"{Glyph(0xFE90)}={Count + 1} {Repeated(Count, _ => $"{Glyph(' ')}=0")} {Glyph(0xFE91)}=0",
            Shaped("\u0628" + new string('\u200D', Count) + "\u0628"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheMarksOfAThaiFontWithoutSubstitutionTableTakeTheirPrivateUseForms(bool useMacCodePoints)
    {
        // The font has the forms of the marks as characters of the private use area, at the code points of the fonts of
        // Windows or of Mac OS, and no substitution table.
        var font = FontTestSupport.Load(FontSamples.ThaiForms(useMacCodePoints));
        int Glyph(int character) => font.Face.MapCodePoint(character);
        int Form(int windows, int mac) => Glyph(useMacCodePoints ? mac : windows);
        string Shaped(string text)
        {
            var buffer = new GlyphBuffer(FontResourceLimits.Default);
            TextShaper.AddText(buffer, text);
            TextShaper.Shape(buffer, font.Face, UnicodeScript.Thai, languages: [], isRightToLeft: false, []);
            return string.Join(' ', buffer.Info.ToArray().Select(glyph => glyph.Glyph));
        }

        // Ko kai, a consonant of the usual shape: a tone mark alone is drawn lower (low mai ek); after a vowel above,
        // it keeps its place.
        Assert.Equal($"{Glyph(0x0E01)} {Form(0xF70A, 0xF88B)}", Shaped("\u0E01\u0E48"));
        Assert.Equal($"{Glyph(0x0E01)} {Glyph(0x0E34)} {Glyph(0x0E48)}", Shaped("\u0E01\u0E34\u0E48"));

        // Po pla has an ascender: the vowel above moves left (left sara i), the tone mark alone is low and left, and
        // the tone mark after a vowel is left.
        Assert.Equal($"{Glyph(0x0E1B)} {Form(0xF701, 0xF885)}", Shaped("\u0E1B\u0E34"));
        Assert.Equal($"{Glyph(0x0E1B)} {Form(0xF705, 0xF88C)}", Shaped("\u0E1B\u0E48"));
        Assert.Equal($"{Glyph(0x0E1B)} {Form(0xF701, 0xF885)} {Form(0xF713, 0xF88A)}", Shaped("\u0E1B\u0E34\u0E48"));

        // Yo ying loses its descender before a vowel below; under do chada, whose descender stays, the vowel is lower.
        Assert.Equal($"{Form(0xF70F, 0xF89A)} {Glyph(0x0E38)}", Shaped("\u0E0D\u0E38"));
        Assert.Equal($"{Glyph(0x0E0E)} {Form(0xF718, 0xF89B)}", Shaped("\u0E0E\u0E38"));

        // The sara am is a nikhahit, which counts as a vowel above, and a sara aa: the tone mark before it keeps its
        // place, on the nikhahit.
        Assert.Equal($"{Glyph(0x0E01)} {Glyph(0x0E4D)} {Glyph(0x0E48)} {Glyph(0x0E32)}", Shaped("\u0E01\u0E48\u0E33"));

        // A second mark below is lower; a mark above something that is no consonant keeps its glyph.
        Assert.Equal($"{Glyph(0x0E01)} {Glyph(0x0E38)} {Form(0xF719, 0xF89C)}", Shaped("\u0E01\u0E38\u0E39"));
        Assert.Equal($"{Glyph(0x0E32)} {Glyph(0x0E48)}", Shaped("\u0E32\u0E48"));

        // A font without the character of a form draws the mark with its own glyph.
        var builder = FontSamples.ThaiForms(useMacCodePoints);
        builder.CharacterMap.Remove(useMacCodePoints ? 0xF88B : 0xF70A);
        font = FontTestSupport.Load(builder);
        Assert.Equal($"{Glyph(0x0E01)} {Glyph(0x0E48)}", Shaped("\u0E01\u0E48"));
    }

    [Fact]
    public void TheSelectorOfAVariationSequenceTheFontHasIsPartOfItsCharacter()
    {
        // A font with two variation sequences of A: one with a glyph of its own (B), one with the glyph of A.
        var builder = FontSamples.Boxes();
        builder.CmapFormats = FontCmapFormats.Format4 | FontCmapFormats.Format14;
        builder.VariationSequences[(0xFE00, 'A')] = FontSamples.BoxB;
        builder.VariationSequences[(0xFE01, 'A')] = -1;
        var font = FontTestSupport.Load(builder);

        // The selector of a sequence the font has leaves no glyph, and what follows keeps its cluster.
        Assert.Equal("3=0+512|4=2+768", Format(Shape(font, "A\uFE00C")));
        Assert.Equal("2=0+1024|4=2+768", Format(Shape(font, "A\uFE01C")));

        // A selector the font has no sequence for is a character without visible form: a glyph that takes no room, in
        // the cluster of its character. Only the first selector after a character is the one of a sequence.
        var unknown = Shape(font, "A\uFE02C");
        Assert.Equal(3, unknown.Length);
        Assert.Equal((2, 0, 1024), (unknown.Info[0].Glyph, unknown.Info[0].Cluster, unknown.Positions[0].XAdvance));
        Assert.Equal((true, 0, 0), (unknown.Info[1].IsIgnorable, unknown.Info[1].Cluster, unknown.Positions[1].XAdvance));
        Assert.Equal(3, Shape(font, "A\uFE00\uFE00C").Length);
        Assert.Equal(FontSamples.BoxB, Shape(font, "A\uFE00\uFE00C").Info[0].Glyph);
    }

    [Fact]
    public void TheLanguageOfARunSelectsALanguageSystemOfTheFont()
    {
        // The language systems of the font, each with a feature that replaces A (glyph 2) by four glyphs, the last of
        // which tells which one it is: ROM (2), SRB (3), ZHT (4). The default language system has no feature.
        var font = FontTestSupport.Load(FontSamples.Languages(["ROM ", "SRB ", "ZHT "]));
        Assert.Equal("2", ShapeInLanguage(font, null));
        Assert.Equal("2 2 2 3", ShapeInLanguage(font, "sr"));
        Assert.Equal("2 2 2 2", ShapeInLanguage(font, "ro"));

        // The first tag of the language the font has: not the one of Moldova nor the one of Hong Kong.
        Assert.Equal("2 2 2 2", ShapeInLanguage(font, "ro-MD"));
        Assert.Equal("2 2 2 4", ShapeInLanguage(font, "zh-HK"));

        // A language the font has no language system for uses the default one, like a text without language.
        Assert.Equal("2", ShapeInLanguage(font, "fr"));
        Assert.Equal("2", ShapeInLanguage(font, "zh"));

        // Each tag of the registry selects its own language system in a font that has them all: the one of index 500 is
        // drawn with the digits 2, 1, 5 and 2 in base 6.
        font = FontTestSupport.Load(FontSamples.Languages());
        var tags = FontSamples.LanguageSystemTags();
        Assert.HasCount(680, tags);
        var buffer = new GlyphBuffer(FontResourceLimits.Default);
        TextShaper.AddText(buffer, "A");
        TextShaper.Shape(buffer, font.Face, UnicodeScript.Latin, [ShapingFeature.ToTag(tags[500])], isRightToLeft: false, []);
        Assert.Equal("4 3 7 4", string.Join(' ', buffer.Info.ToArray().Select(glyph => glyph.Glyph)));

        static string ShapeInLanguage(Font font, string? language)
        {
            var buffer = new GlyphBuffer(FontResourceLimits.Default);
            TextShaper.AddText(buffer, "A");
            TextShaper.Shape(buffer, font.Face, UnicodeScript.Latin, language is null ? [] : OpenTypeLanguage.GetTags(language), isRightToLeft: false, []);
            return string.Join(' ', buffer.Info.ToArray().Select(glyph => glyph.Glyph));
        }
    }

    private static string FormatTag(uint tag) => string.Create(4, tag, (span, value) =>
    {
        for (var i = 0; i < 4; i++)
        {
            span[i] = (char)((value >> (24 - (8 * i))) & 0xFF);
        }
    });

    [Fact]
    public void ALongTextIsShapedWithAFontThatHasManyLookups()
    {
        // Two thousand subtables are tried at each glyph: the work is in proportion with the text, whatever the font
        // has, and is not what the budget of a run bounds.
        var font = FontTestSupport.Load(CreateFontWithSubtables(lookupCount: 1, subtableCount: 2000));
        var buffer = Shape(font, new string('A', 500));
        Assert.Equal(500, buffer.Length);
        Assert.Equal(FontSamples.BoxA, buffer.Info[^1].Glyph);
    }

    [Fact]
    public void TheQuestionsOfTheIndicModelAreChargedToTheRun()
    {
        // The below-base feature has ten lookups of a thousand subtables, all at one place in the font: the passes of these
        // lookups are within what a font can have, but the model asks for each consonant whether one of them replaces it
        // after a halant.
        var builder = CreateFontWithSubtables(lookupCount: 10, subtableCount: 1000, coverageCount: 5);
        "dev2"u8.CopyTo(builder.RawTables["GSUB"].AsSpan(12));
        "blwf"u8.CopyTo(builder.RawTables["GSUB"].AsSpan(32));
        for (var i = 0; i < 4; i++)
        {
            builder.CharacterMap[0x0915 + i] = FontSamples.BoxB + i;
        }

        builder.CharacterMap[0x094D] = FontSamples.BoxB + 4;
        var font = FontTestSupport.Load(builder);
        var exception = Assert.Throws<InvalidFontException>(() => Glyphs(font, "\u0915\u0916\u0917\u0918", UnicodeScript.Devanagari));
        Assert.Contains("unreasonable amount of work", exception.Message, StringComparison.Ordinal);

        // The lookups that apply at none of the glyphs of a question are passed over.
        builder.CharacterMap[0x094D] = FontSamples.BoxA;
        for (var i = 0; i < 4; i++)
        {
            builder.CharacterMap[0x0915 + i] = FontSamples.BoxA;
        }

        Assert.Equal("2 2 2 2", Glyphs(FontTestSupport.Load(builder), "\u0915\u0916\u0917\u0918", UnicodeScript.Devanagari));
    }

    [Theory]
    [InlineData("noto-sans-devanagari/NotoSansDevanagari-Regular.ttf", UnicodeScript.Devanagari, 0x0915, 0x0939, 0x094D)]
    [InlineData("noto-sans-bengali/NotoSansBengali-Regular.ttf", UnicodeScript.Bengali, 0x0995, 0x09B9, 0x09CD)]
    [InlineData("noto-sans-malayalam/NotoSansMalayalam-Regular.ttf", UnicodeScript.Malayalam, 0x0D15, 0x0D39, 0x0D4D)]
    [InlineData("noto-sans-telugu/NotoSansTelugu-Regular.ttf", UnicodeScript.Telugu, 0x0C15, 0x0C39, 0x0C4D)]
    public void TheQuestionsOfTheIndicModelTakeASmallPartOfTheBudgetOfARun(string file, UnicodeScript script, int first, int last, int halant)
    {
        // A text has at most one question of each kind for each letter: the text that has each letter once, after a halant
        // or not, asks the most for its length.
        var face = Font.Load(FixtureRoot.GetDirectory() / "fonts" / file).Face;
        foreach (var hasHalants in new[] { false, true })
        {
            var cache = new ShapingCache();
            var text = string.Concat(Enumerable.Range(first, last - first + 1).Select(codePoint => hasHalants ? $"{(char)codePoint}{(char)halant}{(char)codePoint}" : $"{(char)codePoint}"));
            var asked = Shape(text, cache: null);
            Assert.True(asked > text.Length * 1024L / 2, $"{asked} operations are left for {text.Length} characters");

            // The answers are kept with the other results of the font: they are asked once.
            Assert.Equal(asked, Shape(text, cache));
            Assert.True(Shape(text, cache) > asked);
        }

        long Shape(string text, ShapingCache? cache)
        {
            var buffer = new GlyphBuffer(FontResourceLimits.Default);
            TextShaper.AddText(buffer, text);
            TextShaper.Shape(buffer, face, script, languages: [], isRightToLeft: false, features: [], cache: cache);
            return buffer.RemainingOperations;
        }
    }

    [Fact]
    public void AContextualLookupThatChangesTheNumberOfGlyphsOfALongTextMovesThemOnce()
    {
        // The substitutions a contextual lookup applies leave a gap where they change the number of glyphs: the glyphs
        // after them do not move at each change, and the operations are those of the rules alone.
        var builder = FontSamples.Boxes();
        builder.RawTables["GSUB"] = CreateSubstitutions([0], ContextualSubstitution(FontSamples.BoxA, 1), MultipleSubstitution(FontSamples.BoxA, 2));
        AssertShapesEachRepetitionAlike(FontTestSupport.Load(builder), UnicodeScript.Latin, "AB", "2=0 2=0 3=1");
        var operations = CountOperations(FontTestSupport.Load(builder), new string('A', 1000), UnicodeScript.Latin);
        Assert.InRange(CountOperations(FontTestSupport.Load(builder), new string('A', 80_000), UnicodeScript.Latin), 80 * operations, 81 * operations);

        // A font that multiplies one character into six thousand glyphs first: moving the glyphs after each of them would
        // be more work than one character gets.
        builder.RawTables["GSUB"] = CreateSubstitutions([0, 1], MultipleSubstitution(FontSamples.BoxA, 6000), ContextualSubstitution(FontSamples.BoxA, 2), MultipleSubstitution(FontSamples.BoxA, 2));
        var font = FontTestSupport.Load(builder);
        Assert.Equal(12_000, Shape(font, "A").Length);
        var inPlace = new GlyphBuffer(FontResourceLimits.Default) { DisablesOutput = true };
        TextShaper.AddText(inPlace, "A");
        TextShaper.Shape(inPlace, font.Face, UnicodeScript.Latin, languages: [], isRightToLeft: false, features: []);
        Assert.Equal(12_000, inPlace.Length);

        // Too many glyphs are refused where they are made, as they are in place.
        var limits = new FontResourceLimits { MaxTextGlyphs = 11_999 };
        foreach (var isInPlace in new[] { false, true })
        {
            var buffer = new GlyphBuffer(limits) { DisablesOutput = isInPlace };
            TextShaper.AddText(buffer, "A");
            var exception = Assert.Throws<FontResourceLimitException>(() => TextShaper.Shape(buffer, font.Face, UnicodeScript.Latin, languages: [], isRightToLeft: false, features: []));
            Assert.Equal(12_000, exception.Requested);
            Assert.Equal(11_999, buffer.Length);
        }

        // The Urdu and the Devanagari of a long text, whose rules insert and remove the marks and the dots.
        var fonts = FixtureRoot.GetDirectory() / "fonts";
        var devanagari = Font.Load(fonts / "noto-sans-devanagari/NotoSansDevanagari-Regular.ttf");
        AssertOperationsAreLinear(Font.Load(fonts / "noto-nastaliq-urdu/NotoNastaliqUrdu-Regular.subset.ttf"), UnicodeScript.Arabic, "\u0628\u06CC\u062A ");
        AssertOperationsAreLinear(devanagari, UnicodeScript.Devanagari, "\u0915\u094D\u0937\u093F\u0930\u094D\u0924\u0947 ");

        // Without a dotted circle to put in the broken syllables, a contextual lookup makes a ligature of each of them.
        AssertOperationsAreLinear(WithoutDottedCircle(devanagari), UnicodeScript.Devanagari, "\u200D\u0930\u094D");

        static void AssertOperationsAreLinear(Font font, UnicodeScript script, string text)
        {
            var operations = CountOperations(font, string.Concat(Enumerable.Repeat(text, 100)), script);
            Assert.InRange(CountOperations(font, string.Concat(Enumerable.Repeat(text, 800)), script), 1, 9 * operations);
        }

        static Font WithoutDottedCircle(Font font)
        {
            var tables = new SortedDictionary<uint, byte[]>();
            foreach (var tag in font.Face.TableTags)
            {
                Assert.True(font.Face.TryGetTable(tag, out var table));
                tables[tag] = table.ToArray();
            }

            // A character map of one group per character.
            Assert.NotEqual(0, font.Face.MapCodePoint(0x25CC));
            var groups = new List<uint>();
            foreach (var codePoint in Enumerable.Range(0x0900, 0x80).Append(0x200D))
            {
                groups.AddRange([(uint)codePoint, (uint)codePoint, (uint)font.Face.MapCodePoint(codePoint)]);
            }

            uint[] map = [0x0000_0001, 0x0003_000A, 12, 0x000C_0000, 16 + ((uint)groups.Count * 4), 0, (uint)groups.Count / 3, .. groups];
            tables[FontTags.Cmap] = [.. map.SelectMany(value => new[] { (byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value })];
            return Font.Load(FontSubsetter.WriteSfnt(FontTags.TrueType, tables));
        }
    }

    [Theory]
    [InlineData("A", "")]
    [InlineData("BA", "3=0")]
    [InlineData("AB", "5=0")]
    public void ALookupAfterOneThatRemovedTheLastGlyphIsNotApplied(string text, string expected)
    {
        // The rule removes the A, then replaces the glyph that takes its place by D: there is none at the end of the text.
        var builder = FontSamples.Boxes();
        builder.RawTables["GSUB"] = CreateSubstitutions(
            [0],
            Lookup(5, 3, 1, 2, 16, 0, 1, 0, 2, 1, 1, FontSamples.BoxA),
            Lookup(2, 1, 8, 1, 14, 1, 1, FontSamples.BoxA, 0),
            Lookup(1, 1, 6, FontSamples.TriangleD - FontSamples.BoxB, 1, 1, FontSamples.BoxB));
        var font = FontTestSupport.Load(builder);
        Assert.Equal(expected, Clusters(font, text, UnicodeScript.Latin));

        // The same without the digests of the lookups, and with a cache.
        var buffer = new GlyphBuffer(FontResourceLimits.Default);
        var cache = new ShapingCache();
        for (var i = 0; i < 2; i++)
        {
            buffer.Clear();
            TextShaper.AddText(buffer, text);
            TextShaper.Shape(buffer, font.Face, UnicodeScript.Latin, languages: [], isRightToLeft: false, features: [], cache: cache);
            Assert.Equal(expected, string.Join(' ', buffer.Info.ToArray().Select(info => $"{info.Glyph}={info.Cluster}")));
        }

        buffer.Clear();
        TextShaper.AddText(buffer, text);
        buffer.StartShaping();
        foreach (ref var info in buffer.Info)
        {
            info.Glyph = info.CodePoint == 'A' ? FontSamples.BoxA : FontSamples.BoxB;
            info.Mask = 1;
        }

        var applier = new LayoutApplier(buffer, font.Face);
        applier.Begin(font.Face.Gsub!, font.Face.GsubData, isPositioning: false, isRightToLeft: false);
        applier.ApplyLookup(0, mask: 1);
        Assert.Equal(expected, string.Join(' ', buffer.Info.ToArray().Select(info => $"{info.Glyph}={info.Cluster}")));
    }

    [Fact]
    public void TheRulesAndTheLigaturesThatShareTheirFirstGlyphsAreCharged()
    {
        // Two thousand ligatures at an offset, tried in order at each glyph of a long text, are what a font may have.
        var text = new string('A', 500);
        var builder = FontSamples.Boxes();
        builder.RawTables["GSUB"] = CreateSubstitutions([0], Ligatures(count: 2000, length: 4));
        Assert.Equal(500, Shape(FontTestSupport.Load(builder), text).Length);
        builder.RawTables["GSUB"] = CreateSubstitutions([0], Rules(count: 2000, length: 4));
        Assert.Equal(500, Shape(FontTestSupport.Load(builder), text).Length);

        // Thirty thousand of them that fail on their sixty-fourth glyph are not.
        foreach (var lookup in new[] { Ligatures(count: 30_000, length: 64), Rules(count: 30_000, length: 64) })
        {
            builder.RawTables["GSUB"] = CreateSubstitutions([0], lookup);
            var exception = Assert.Throws<InvalidFontException>(() => Shape(FontTestSupport.Load(builder), new string('A', 100)));
            Assert.Contains("unreasonable amount of work", exception.Message, StringComparison.Ordinal);
        }

        // The sequences before and after the one of a rule have no greatest length: they are matched whatever theirs is.
        var length = 100;
        builder.RawTables["GSUB"] = CreateSubstitutions(
            [0],
            Lookup(
                6,
                [1, 8, 1, 14, 1, 1, FontSamples.BoxB, 1, 4, length, .. Enumerable.Repeat(FontSamples.BoxA, length), 1, length, .. Enumerable.Repeat(FontSamples.BoxA, length), 1, 0, 1]),
            Lookup(1, 1, 6, FontSamples.TriangleD - FontSamples.BoxB, 1, 1, FontSamples.BoxB));
        var font = FontTestSupport.Load(builder);
        var context = new string('A', length);
        Assert.Equal(FontSamples.TriangleD, Shape(font, context + "B" + context).Info[length].Glyph);
        Assert.Equal(FontSamples.BoxB, Shape(font, context[1..] + "B" + context).Info[length - 1].Glyph);
        Assert.Equal(FontSamples.BoxB, Shape(font, context + "B" + context[1..]).Info[length].Glyph);

        // The coverage table, then the set at 14: the offsets of the ligatures, which are one table.
        static byte[] Ligatures(int count, int length)
            => Lookup(4, [1, 8, 1, 14, 1, 1, FontSamples.BoxA, count, .. Enumerable.Repeat(2 + (count * 2), count), FontSamples.TriangleD, length, .. Enumerable.Repeat(FontSamples.BoxA, length - 2), FontSamples.BoxB]);

        static byte[] Rules(int count, int length)
            => Lookup(5, [1, 8, 1, 14, 1, 1, FontSamples.BoxA, count, .. Enumerable.Repeat(2 + (count * 2), count), length, 0, .. Enumerable.Repeat(FontSamples.BoxA, length - 2), FontSamples.BoxB]);
    }

    [Theory]
    [InlineData("multiple", "3=0|4=2", 2, new int[] { 1, 8, 1, 0, 1, 1, 2 })]
    [InlineData("alternate", "2=0|3=1|4=2", 3, new int[] { 1, 8, 1, 0, 1, 1, 2 })]
    [InlineData("ligature set", "2=0|3=1|4=2", 4, new int[] { 1, 8, 1, 0, 1, 1, 2 })]
    [InlineData("ligature", "4=0|4=2", 4, new int[] { 1, 8, 1, 14, 1, 1, 2, 2, 0, 6, 4, 2, 3 })]
    [InlineData("coverage of a sequence", "2=0|3=1|4=2", 5, new int[] { 3, 2, 1, 14, 0, 0, 1, 1, 1, 2 })]
    [InlineData("coverage after a sequence", "2=0|3=1|4=2", 6, new int[] { 3, 0, 1, 18, 1, 0, 1, 0, 1, 1, 1, 2 })]
    [InlineData("coverage after a glyph", "2=0|3=1|4=2", 8, new int[] { 1, 14, 0, 1, 0, 1, 4, 1, 1, 2 })]
    [InlineData("coverage before a glyph", "2=0|3=1|4=2", 8, new int[] { 1, 14, 1, 0, 0, 1, 4, 1, 1, 3 })]
    [InlineData("extension", "2=0|3=1|4=2", 7, new int[] { 1, 1, 0, 0 })]
    [InlineData("rule set", "2=0|3=1|4=2", 5, new int[] { 1, 8, 1, 0, 1, 1, 2 })]
    [InlineData("rule", "4=0|3=1|4=2", 5, new int[] { 1, 8, 1, 14, 1, 1, 2, 2, 0, 6, 2, 1, 3, 0, 1 })]
    [InlineData("chained rule", "4=0|3=1|4=2", 6, new int[] { 1, 8, 1, 14, 1, 1, 2, 2, 0, 6, 0, 2, 3, 0, 1, 0, 1 })]
    public void ANullOffsetOfASubstitutionIsNoTable(string name, string expected, int type, int[] subtable)
    {
        // A B C, and a lookup 1 that replaces A by C. The reference shaper gives these glyphs, but for a null rule, which it
        // takes for a rule that matches and applies nothing.
        var builder = FontSamples.Boxes();
        builder.KerningPairs.Clear();
        builder.RawTables["GSUB"] = CreateSubstitutions([0], Lookup(type, subtable), Lookup(1, 1, 6, FontSamples.BoxC - FontSamples.BoxA, 1, 1, FontSamples.BoxA));
        Assert.Equal((name, expected), (name, Clusters(FontTestSupport.Load(builder), "ABC", UnicodeScript.Latin).Replace(' ', '|')));
    }

    [Fact]
    public void ANullOffsetOfAPositionIsNoTable()
    {
        // The pairs: the set of A, the classes of the first glyphs and those of the second ones, which are then all 0.
        Assert.Equal("2=0+1024|3=1+512", ShapeWith("kern", "AB", 2, 1, 12, 4, 0, 1, 0, 1, 1, FontSamples.BoxA));
        Assert.Equal("2=0+924|3=1+512", ShapeWith("kern", "AB", 2, 2, 20, 4, 0, 0, 26, 1, 2, 0, -100, 1, 1, FontSamples.BoxA, 2, 1, FontSamples.BoxB, FontSamples.BoxB, 1));
        Assert.Equal("2=0+924|3=1+512", ShapeWith("kern", "AB", 2, 2, 18, 4, 0, 24, 0, 1, 1, -100, 1, 1, FontSamples.BoxA, 2, 0));

        // A mark on a base: their coverage tables at 12 and 18, the array of marks at 24, the array of bases at 36.
        Assert.Equal("2=0+1024|9=0@-774,340+0", ShapeWith("mark", "A\u0301", 4, Mark(18, 24, 36, 6, 4)));
        Assert.Equal("2=0+1024|9=0+0", ShapeWith("mark", "A\u0301", 4, Mark(0, 24, 36, 6, 4)));
        Assert.Equal("2=0+1024|9=0+0", ShapeWith("mark", "A\u0301", 4, Mark(18, 0, 36, 6, 4)));
        Assert.Equal("2=0+1024|9=0+0", ShapeWith("mark", "A\u0301", 4, Mark(18, 24, 0, 6, 4)));
        Assert.Equal("2=0+1024|9=0+0", ShapeWith("mark", "A\u0301", 4, Mark(18, 24, 36, 6, 0)));

        // A mark without anchor is placed by its origin, as in the reference shaper.
        Assert.Equal("2=0+1024|9=0@-724,400+0", ShapeWith("mark", "A\u0301", 4, Mark(18, 24, 36, 0, 4)));

        static int[] Mark(int baseCoverage, int markArray, int baseArray, int markAnchor, int baseAnchor)
            => [1, 12, baseCoverage, 1, markArray, baseArray, 1, 1, FontSamples.AcuteMark, 1, 1, FontSamples.BoxA, 1, 0, markAnchor, 1, 50, 60, 1, baseAnchor, 1, 300, 400];

        static string ShapeWith(string feature, string text, int type, params int[] subtable)
        {
            var builder = FontSamples.Boxes();
            builder.CharacterMap.Remove(0x00C1);
            builder.KerningPairs.Clear();
            builder.RawTables["GPOS"] = CreateLayoutTable(feature, [0], Lookup(type, subtable));
            return Format(Shape(FontTestSupport.Load(builder), text));
        }
    }

    [Fact]
    public void TheSelectorsAndTheCharactersWithoutVisibleFormOfALongTextLeaveItInOnePass()
    {
        // Each selector or character removed would move the glyphs after it: a long text would take a time in
        // proportion with its square. The glyphs and clusters are those of each part of the text alone.
        var builder = FontSamples.Boxes();
        builder.CmapFormats = FontCmapFormats.Format4 | FontCmapFormats.Format14;
        builder.VariationSequences[(0xFE00, 'A')] = FontSamples.BoxB;
        builder.VariationSequences[(0xFE01, 'A')] = -1;
        var font = FontTestSupport.Load(builder);
        AssertShapesEachRepetitionAlike(font, UnicodeScript.Latin, "A\uFE00C", "3=0 4=2");
        AssertShapesEachRepetitionAlike(font, UnicodeScript.Latin, "A\uFE01C\uFE02", "2=0 4=2 1=2");

        // A font without space: the characters without visible form are removed.
        builder.CharacterMap.Remove(' ');
        builder.CharacterMap.Remove(0xA0);
        font = FontTestSupport.Load(builder);
        AssertShapesEachRepetitionAlike(font, UnicodeScript.Latin, "A\u200BB", "2=0 3=2");
        AssertShapesEachRepetitionAlike(font, UnicodeScript.Latin, "A\u00AD\u2060\u200B", "2=0");
    }

    [Fact]
    public void TheCharactersOfALongTextAreComposedAndDecomposedInOnePass()
    {
        // The font has U+00C1: a character and its mark are composed, each composition removing a glyph.
        AssertShapesEachRepetitionAlike(Boxes, UnicodeScript.Latin, "A\u0301B", "10=0 3=2");

        // A font without U+00C1: the character is decomposed, each decomposition inserting a glyph.
        var builder = FontSamples.Boxes();
        builder.CharacterMap.Remove(0x00C1);
        var font = FontTestSupport.Load(builder);
        AssertShapesEachRepetitionAlike(font, UnicodeScript.Latin, "\u00C1B", "2=0 9=0 3=1");
    }

    [Fact]
    public void ALongRunOfMarksIsSortedByClassKeepingTheOrderOfTheMarksOfAClass()
    {
        // The marks of A, by class: the grave below (220), then the acute and the diaeresis above (230), in the order
        // of the text. They are one cluster.
        var builder = FontSamples.Boxes();
        builder.CharacterMap.Remove(0x00C1);
        builder.CharacterMap[0x0316] = FontSamples.Boxa;
        builder.CharacterMap[0x0308] = FontSamples.ScaledH;
        var font = FontTestSupport.Load(builder);
        var buffer = Shape(font, "A" + string.Concat(Enumerable.Repeat("\u0301\u0316\u0308", 1000)));
        int[] expected = [FontSamples.BoxA, .. Enumerable.Repeat(FontSamples.Boxa, 1000), .. Enumerable.Repeat(new[] { FontSamples.AcuteMark, FontSamples.ScaledH }, 1000).SelectMany(glyphs => glyphs)];
        Assert.Equal(expected, buffer.Info.ToArray().Select(info => info.Glyph));
        Assert.All(buffer.Info.ToArray(), info => Assert.Equal(0, info.Cluster));
        Assert.Equal("2=0 8=0 9=0 11=0", Clusters(font, "A\u0301\u0316\u0308", UnicodeScript.Latin));
    }

    [Fact]
    public void TheSaraAmOfALongTextAreDecomposedInOnePass()
    {
        // Thai: ko kai (2), mai ek (3), nikhahit (4), sara aa (5).
        var builder = FontSamples.Boxes();
        builder.CharacterMap[0x0E01] = FontSamples.BoxA;
        builder.CharacterMap[0x0E48] = FontSamples.BoxB;
        builder.CharacterMap[0x0E4D] = FontSamples.BoxC;
        builder.CharacterMap[0x0E32] = FontSamples.TriangleD;
        var font = FontTestSupport.Load(builder);
        AssertShapesEachRepetitionAlike(font, UnicodeScript.Thai, "\u0E01\u0E48\u0E33", "2=0 4=0 3=0 5=0");
        AssertShapesEachRepetitionAlike(font, UnicodeScript.Thai, "\u0E01\u0E33\u0E4D\u0E32", "2=0 4=0 5=0 4=0 5=3");

        // A sara am after a sara am joins its cluster: the cluster of a text of sara am is the whole text.
        var buffer = new GlyphBuffer(FontResourceLimits.Default);
        TextShaper.AddText(buffer, "\u0E01" + new string('\u0E33', 20000));
        TextShaper.Shape(buffer, font.Face, UnicodeScript.Thai, languages: [], isRightToLeft: false, features: []);
        Assert.Equal(40001, buffer.Length);
        Assert.Equal([FontSamples.BoxA, FontSamples.BoxC, FontSamples.TriangleD, FontSamples.BoxC], buffer.Info[..4].ToArray().Select(info => info.Glyph));
        Assert.All(buffer.Info.ToArray(), info => Assert.Equal(0, info.Cluster));
    }

    [Fact]
    public void TheSyllablesOfALongHangulTextAreComposedInOnePass()
    {
        // A leading consonant (2), a vowel (3), a trailing consonant (4), the syllables they make without (5) and with
        // (6) the trailing consonant, a tone mark (7, with a width) and the dotted circle (8).
        var builder = FontSamples.Boxes();
        builder.CharacterMap[0x1100] = FontSamples.BoxA;
        builder.CharacterMap[0x1161] = FontSamples.BoxB;
        builder.CharacterMap[0x11A8] = FontSamples.BoxC;
        builder.CharacterMap[0xAC00] = FontSamples.TriangleD;
        builder.CharacterMap[0xAC01] = FontSamples.FrameE;
        builder.CharacterMap[0x302E] = FontSamples.OverlapF;
        builder.CharacterMap[0x25CC] = FontSamples.Boxa;
        var font = FontTestSupport.Load(builder);
        AssertShapesEachRepetitionAlike(font, UnicodeScript.Hangul, "\u1100\u1161", "5=0");
        AssertShapesEachRepetitionAlike(font, UnicodeScript.Hangul, "\u1100\u1161\u11A8\u302E", "7=0 6=0");
        AssertShapesEachRepetitionAlike(font, UnicodeScript.Hangul, "\uAC00\u11A8\uAC00\u302E", "6=0 7=2 5=2");
        AssertShapesEachRepetitionAlike(font, UnicodeScript.Hangul, "\u1100\u302E", "2=0 7=0 8=0");

        // A font without the syllable of a block draws it with its letters.
        builder.CharacterMap.Remove(0xAC01);
        font = FontTestSupport.Load(builder);
        AssertShapesEachRepetitionAlike(font, UnicodeScript.Hangul, "\uAC01", "2=0 3=0 4=0");
        AssertShapesEachRepetitionAlike(font, UnicodeScript.Hangul, "\uAC00\u11A8\u302E", "7=0 2=0 3=0 4=0");
    }

    /// <summary>
    /// Shapes a text and the text repeated many times: the glyphs of each repetition are the glyphs of the text, with
    /// the clusters of its characters.
    /// </summary>
    private static void AssertShapesEachRepetitionAlike(Font font, UnicodeScript script, string text, string expected)
    {
        const int Count = 10_000;
        Assert.Equal(expected, Clusters(font, text, script));
        var glyphs = new GlyphBuffer(FontResourceLimits.Default);
        TextShaper.AddText(glyphs, text);
        TextShaper.Shape(glyphs, font.Face, script, languages: [], isRightToLeft: false, features: []);
        var once = glyphs.Info.ToArray();

        var buffer = new GlyphBuffer(FontResourceLimits.Default);
        TextShaper.AddText(buffer, string.Concat(Enumerable.Repeat(text, Count)));
        TextShaper.Shape(buffer, font.Face, script, languages: [], isRightToLeft: false, features: []);
        var expectedGlyphs = Enumerable.Range(0, Count).SelectMany(repetition => once.Select(info => (info.Glyph, info.Cluster + (repetition * text.Length)))).ToArray();
        Assert.Equal(expectedGlyphs, buffer.Info.ToArray().Select(info => (info.Glyph, info.Cluster)).ToArray());
    }

    /// <summary>Shapes a text and counts the operations it took of the budget of the run.</summary>
    private static long CountOperations(Font font, string text, UnicodeScript script)
    {
        var buffer = new GlyphBuffer(FontResourceLimits.Default);
        TextShaper.AddText(buffer, text);
        buffer.StartShaping();
        var budget = buffer.RemainingOperations;
        TextShaper.Shape(buffer, font.Face, script, languages: [], isRightToLeft: false, features: []);
        return budget - buffer.RemainingOperations;
    }

    /// <summary>Creates a lookup of one subtable, given as its 16-bit values.</summary>
    private static byte[] Lookup(int type, params int[] subtable) => LookupWithFlag(type, flag: 0, subtable);

    private static byte[] LookupWithFlag(int type, int flag, params int[] subtable)
        => [.. new[] { type, flag, 1, 8 }.Concat(subtable).SelectMany(value => new[] { (byte)(value >> 8), (byte)value })];

    /// <summary>Creates a GSUB table whose <c>ccmp</c> feature has some of the lookups, given as tables.</summary>
    private static byte[] CreateSubstitutions(int[] featureLookups, params byte[][] lookups) => CreateLayoutTable("ccmp", featureLookups, lookups);

    /// <summary>Creates a GSUB or GPOS table whose feature has some of the lookups, given as tables.</summary>
    private static byte[] CreateLayoutTable(string feature, int[] featureLookups, params byte[][] lookups)
    {
        var table = new List<byte>();
        void UInt16(int value)
        {
            table.Add((byte)(value >> 8));
            table.Add((byte)value);
        }

        // The header, the script list (the default script, whose default language system has the feature 0) at 10,
        // the feature list at 30, then the lookup list.
        UInt16(1);
        UInt16(0);
        UInt16(10);
        UInt16(30);
        UInt16(30 + 12 + (featureLookups.Length * 2));
        UInt16(1);
        table.AddRange("DFLT"u8.ToArray());
        UInt16(8);
        UInt16(4);
        UInt16(0);
        UInt16(0);
        UInt16(0xFFFF);
        UInt16(1);
        UInt16(0);

        UInt16(1);
        table.AddRange(Encoding.ASCII.GetBytes(feature));
        UInt16(8);
        UInt16(0);
        UInt16(featureLookups.Length);
        foreach (var lookup in featureLookups)
        {
            UInt16(lookup);
        }

        UInt16(lookups.Length);
        var offset = 2 + (lookups.Length * 2);
        foreach (var lookup in lookups)
        {
            UInt16(offset);
            offset += lookup.Length;
        }

        foreach (var lookup in lookups)
        {
            table.AddRange(lookup);
        }

        return [.. table];
    }

    /// <summary>Creates a lookup that replaces a glyph by a number of copies of it (GSUB type 2).</summary>
    private static byte[] MultipleSubstitution(int glyph, int count)
    {
        var table = new List<byte>();
        void UInt16(int value)
        {
            table.Add((byte)(value >> 8));
            table.Add((byte)value);
        }

        // The lookup, its subtable at 8, the sequence at 8 from the subtable, then the coverage table.
        UInt16(2);
        UInt16(0);
        UInt16(1);
        UInt16(8);
        UInt16(1);
        UInt16(8 + 2 + (count * 2));
        UInt16(1);
        UInt16(8);
        UInt16(count);
        for (var i = 0; i < count; i++)
        {
            UInt16(glyph);
        }

        UInt16(1);
        UInt16(1);
        UInt16(glyph);
        return [.. table];
    }

    /// <summary>Creates a lookup that applies another lookup at each glyph of a kind (GSUB type 5, format 3).</summary>
    private static byte[] ContextualSubstitution(int glyph, int lookup)
    {
        var table = new List<byte>();
        void UInt16(int value)
        {
            table.Add((byte)(value >> 8));
            table.Add((byte)value);
        }

        // The lookup, its subtable at 8: one glyph, one lookup record, the coverage table at 12 from the subtable.
        UInt16(5);
        UInt16(0);
        UInt16(1);
        UInt16(8);
        UInt16(3);
        UInt16(1);
        UInt16(1);
        UInt16(12);
        UInt16(0);
        UInt16(lookup);
        UInt16(1);
        UInt16(1);
        UInt16(glyph);
        return [.. table];
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void TheDigestOfTheGlyphsALookupAppliesAtContainsEveryOneOfThem()
    {
        // A lookup is passed over at a glyph its digest does not contain: a digest may contain more glyphs than were
        // added, never fewer.
        var random = new Random(1234);
        for (var round = 0; round < 300; round++)
        {
            var digest = default(GlyphDigest);
            var glyphs = new HashSet<int>();
            var count = random.Next(1, 40);
            for (var i = 0; i < count; i++)
            {
                var first = random.Next(0, 65536);
                if (random.Next(3) == 0)
                {
                    var last = Math.Min(65535, first + random.Next(0, round % 2 == 0 ? 20 : 2000));
                    digest.AddRange(first, last);
                    for (var glyph = first; glyph <= last; glyph++)
                    {
                        glyphs.Add(glyph);
                    }
                }
                else
                {
                    digest.Add(first);
                    glyphs.Add(first);
                }
            }

            foreach (var glyph in glyphs)
            {
                Assert.True(digest.MayContain(glyph), $"glyph {glyph}");
            }
        }

        // A few glyphs leave out most of the others; an empty range adds nothing.
        var small = default(GlyphDigest);
        small.Add(5);
        small.Add(300);
        small.AddRange(7, 6);
        Assert.True(Enumerable.Range(0, 65536).Count(small.MayContain) < 200);
        Assert.False(default(GlyphDigest).MayContain(0));
        Assert.All(Enumerable.Range(0, 65536), glyph => Assert.True(GlyphDigest.All.MayContain(glyph)));
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void TheSubtablesALookupIsTriedWithAtAGlyphAreThoseWhoseDigestsMayContainIt()
    {
        // A lookup with many subtables finds them from the bits of the glyph: the same subtables, in the same order, as
        // testing the digest of each one.
        var random = new Random(4321);
        foreach (var count in new[] { 2, 15, 16, 17, 63, 64, 65, 128, 200, 738 })
        {
            var digests = new GlyphDigest[count];
            for (var i = 0; i < count; i++)
            {
                switch (random.Next(8))
                {
                    case 0:
                        digests[i] = GlyphDigest.All;
                        break;

                    case 1:
                        break;

                    default:
                        for (var j = random.Next(1, 30); j > 0; j--)
                        {
                            var first = random.Next(0, 3000);
                            if (random.Next(4) == 0)
                            {
                                digests[i].AddRange(first, first + random.Next(0, 300));
                            }
                            else
                            {
                                digests[i].Add(first);
                            }
                        }

                        break;
                }
            }

            var subtables = new SubtableDigests(digests);
            Assert.Equal(count >= 16, subtables.IsIndexed);
            if (!subtables.IsIndexed)
                continue;

            for (var glyph = 0; glyph < 4096; glyph++)
            {
                var expected = Enumerable.Range(0, count).Where(i => digests[i].MayContain(glyph));
                var actual = new List<int>();
                for (var word = 0; word < subtables.WordCount; word++)
                {
                    var candidates = subtables.GetCandidates(word, glyph);
                    for (var bit = 0; bit < 64; bit++)
                    {
                        if ((candidates & (1UL << bit)) != 0)
                        {
                            actual.Add((word * 64) + bit);
                        }
                    }
                }

                Assert.Equal(expected, actual);
            }
        }
    }

    [Theory]
    [InlineData("noto-sans/NotoSans-Regular.subset.ttf", UnicodeScript.Latin, false, "fiflAVTo.,ae 1234\u2044\u0301\u0308\u0327\u200B\u200C\u200D")]
    [InlineData("noto-sans-cff/NotoSans-Regular.subset.otf", UnicodeScript.Latin, false, "fiflAVTo 1234\u2044\u2044\u0301\u200B")]
    [InlineData("noto-sans-cjk/NotoSansCJKjp-Regular.subset.otf", UnicodeScript.Latin, false, "AVo 1234\u2044\u2044\u65E5\u3002")]
    [InlineData("noto-sans-hebrew/NotoSansHebrew-Regular.without-gpos.ttf", UnicodeScript.Hebrew, true, "\u05D0\u05D1\u05D2\u05D3\u05DC\u05E9\u05B0\u05B4\u05B8\u05BC\u05C1 \u200B\u200C")]
    [InlineData("noto-naskh-arabic/NotoNaskhArabic-Regular.subset.ttf", UnicodeScript.Arabic, true, "\u0627\u0628\u062A\u062D\u0644\u0645\u0646\u0647\u0648\u064A\u0640\u064E\u0650\u0651 \u200C\u200D")]
    [InlineData("noto-sans-syriac/NotoSansSyriac-Regular.ttf", UnicodeScript.Syriac, true, "\u0710\u0712\u0713\u0715\u0717\u0718\u071F\u0720\u0722\u072A\u0730\u0733 \u200C")]
    [InlineData("noto-sans-syriac/NotoSansSyriac-Regular.ttf", UnicodeScript.Syriac, true, "\u070F\u070F\u0710\u0712\u0713\u0715\u0717\u0720\u0730   \u200C")]
    [InlineData("noto-sans-devanagari/NotoSansDevanagari-Regular.ttf", UnicodeScript.Devanagari, false, "\u0915\u0917\u0930\u0937\u0924\u092A\u094D\u093F\u0940\u0947\u094B\u0902\u093C \u200C\u200D")]
    [InlineData("noto-sans-bengali/NotoSansBengali-Regular.ttf", UnicodeScript.Bengali, false, "\u0995\u0997\u09B0\u09B7\u09A4\u09AA\u09CD\u09BF\u09C0\u09C7\u09CB\u0982\u09BC \u200C\u200D")]
    [InlineData("noto-serif-tibetan/NotoSerifTibetan-Regular.ttf", UnicodeScript.Tibetan, false, "\u0F40\u0F42\u0F51\u0F56\u0F62\u0F66\u0F90\u0FB1\u0FB2\u0F72\u0F74\u0F7C\u0F0B ")]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void ShapingTheTwoPartsOfATextCutWhereItIsNotUnsafeToBreakGivesTheGlyphsOfTheText(string file, UnicodeScript script, bool isRightToLeft, string alphabet)
    {
        // Where a line can end, a glyph that is not unsafe to break starts a part of the text that is shaped alone as it
        // is in the text: its glyphs and their positions are the same, and so are those of the part before it. A layout
        // keeps the glyphs of the parts of a text cut into lines where it can, instead of shaping them again.
        var face = Font.Load(FixtureRoot.GetDirectory() / "fonts" / file).Face;
        var random = new Random(file.Length);
        var cuts = 0;
        for (var iteration = 0; iteration < 150; iteration++)
        {
            var text = new string(Enumerable.Range(0, random.Next(2, 24)).Select(_ => alphabet[random.Next(alphabet.Length)]).ToArray());
            var whole = ShapeLogically(text, 0);
            foreach (var lineBreak in Unicode.EnumerateLineBreaks(text, UnicodeLineBreakStrictness.Anywhere, UnicodeWordBreakBehavior.BreakAll))
            {
                var position = lineBreak.Index;
                if (position >= text.Length)
                    continue;

                var starts = whole.Where(glyph => glyph.Cluster == position).ToArray();
                if (starts.Length == 0 || starts.Any(glyph => glyph.IsUnsafeToBreak))
                    continue;

                cuts++;
                var parts = ShapeLogically(text[..position], 0).Concat(ShapeLogically(text[position..], position));
                Assert.Equal(whole.Select(Format), parts.Select(Format));
            }
        }

        Assert.True(cuts > 100);

        // The glyphs and their positions in the order of the text, whatever the direction of the run.
        (GlyphInfo Info, GlyphPosition Position, int Cluster, bool IsUnsafeToBreak)[] ShapeLogically(string text, int clusterOffset)
        {
            var buffer = new GlyphBuffer(FontResourceLimits.Default);
            TextShaper.AddText(buffer, text, clusterOffset);
            TextShaper.Shape(buffer, face, script, languages: [], isRightToLeft, features: []);
            var glyphs = new (GlyphInfo, GlyphPosition, int, bool)[buffer.Length];
            for (var i = 0; i < buffer.Length; i++)
            {
                glyphs[i] = (buffer.Info[i], buffer.Positions[i], buffer.Info[i].Cluster, buffer.Info[i].IsUnsafeToBreak);
            }

            if (isRightToLeft)
            {
                Array.Reverse(glyphs);
            }

            return glyphs;
        }

        static string Format((GlyphInfo Info, GlyphPosition Position, int Cluster, bool IsUnsafeToBreak) glyph)
            => string.Create(CultureInfo.InvariantCulture, $"{glyph.Info.Glyph}={glyph.Cluster}@{glyph.Position.XOffset},{glyph.Position.YOffset}+{glyph.Position.XAdvance},{glyph.Position.YAdvance}");
    }

    [Theory]
    [InlineData("noto-sans/NotoSans-Regular.subset.ttf", UnicodeScript.Latin, false, "fffiflffiffl AVTo.,ae 1234\u2044\u0301\u0308\u0327\u200B\u200C\u200D", true)]
    [InlineData("noto-naskh-arabic/NotoNaskhArabic-Regular.subset.ttf", UnicodeScript.Arabic, true, "\u0627\u0628\u062A\u062D\u0644\u0644\u0645\u0646\u0647\u0648\u064A\u0640\u064E\u0650\u0651 \u200C\u200D", true)]
    [InlineData("noto-nastaliq-urdu/NotoNastaliqUrdu-Regular.subset.ttf", UnicodeScript.Arabic, true, "\u0627\u0628\u062A\u062D\u0644\u0645\u0646\u0647\u0648\u06CC\u06D2\u0640\u064E\u0650\u0651 \u200C", true)]
    [InlineData("noto-sans-devanagari/NotoSansDevanagari-Regular.ttf", UnicodeScript.Devanagari, false, "\u0915\u0917\u0930\u0937\u0924\u092A\u094D\u094D\u093F\u0940\u0947\u094B\u0902\u093C \u200C\u200D", true)]
    [InlineData("noto-sans-khmer/NotoSansKhmer-Regular.ttf", UnicodeScript.Khmer, false, "\u1780\u1781\u1784\u1793\u179A\u179F\u17A2\u17D2\u17D2\u17B6\u17C1\u17C4\u17BB\u17C6\u17CB \u200C\u200D", true)]
    [InlineData("noto-sans-myanmar/NotoSansMyanmar-Regular.ttf", UnicodeScript.Myanmar, false, "\u1000\u1001\u1004\u1010\u101B\u101E\u1039\u103A\u102B\u102D\u102F\u1031\u1036\u103B\u103C\u103E \u200C\u200D", true)]
    [InlineData("noto-sans-hebrew/NotoSansHebrew-Regular.ttf", UnicodeScript.Hebrew, true, "\u05D0\u05D1\u05D2\u05D3\u05DC\u05E9\u05EA\u05B0\u05B4\u05B8\u05BC\u05BD\u05C1\u05C2\u034F \u200C", false)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void APassThatWritesItsGlyphsToAnOutputGivesTheGlyphsOfAPassInPlace(string file, UnicodeScript script, bool isRightToLeft, string alphabet, bool changesLength)
    {
        // The substitutions without context write the glyphs of their pass to a second array; the glyphs, their
        // clusters, their ligature components and every other field are those the substitutions give in place.
        var face = Font.Load(FixtureRoot.GetDirectory() / "fonts" / file).Face;
        var random = new Random(file.Length);
        var inPlace = new GlyphBuffer(FontResourceLimits.Default) { DisablesOutput = true };
        var everyGlyph = new GlyphBuffer(FontResourceLimits.Default) { ReadsEveryGlyph = true };
        var output = new GlyphBuffer(FontResourceLimits.Default);
        var hasChangedLength = false;
        for (var iteration = 0; iteration < 6; iteration++)
        {
            // Some characters are repeated: the searches of the lookups that pass over them are long.
            var text = string.Concat(Enumerable.Range(0, random.Next(500, 2000)).Select(_ => new string(alphabet[random.Next(alphabet.Length)], random.Next(50) == 0 ? 40 : 1)));
            Shape(inPlace, text);
            Shape(output, text);
            if (iteration < 2)
            {
                // Neither do the glyphs depend on what the searches of a lookup remember.
                Shape(everyGlyph, text);
                Assert.True(everyGlyph.Info.SequenceEqual(output.Info, EqualityComparer<GlyphInfo>.Default));
                Assert.True(everyGlyph.Positions.SequenceEqual(output.Positions, EqualityComparer<GlyphPosition>.Default));
            }

            hasChangedLength |= output.Length != text.Length;
            Assert.Equal(inPlace.Length, output.Length);
            for (var i = 0; i < output.Length; i++)
            {
                Assert.Equal(Format(inPlace.Info[i], inPlace.Positions[i]), Format(output.Info[i], output.Positions[i]));
            }
        }

        Assert.Equal(changesLength, hasChangedLength);

        void Shape(GlyphBuffer buffer, string text)
        {
            buffer.Clear();
            TextShaper.AddText(buffer, text, 0);
            TextShaper.Shape(buffer, face, script, languages: [], isRightToLeft, features: []);
        }

        static string Format(in GlyphInfo info, in GlyphPosition position) => string.Create(
            CultureInfo.InvariantCulture,
            $"{info.Glyph} {info.Cluster} {info.CodePoint} {info.Mask} {info.Props} {info.MarkAttachmentClass} {info.Category} {info.CombiningClass} {info.Flags} {info.LigatureId} {info.LigatureComponent} {info.ShaperData} {info.Syllable} {info.SyllablePosition} {info.SyllableCategory} @{position.XOffset},{position.YOffset}+{position.XAdvance},{position.YAdvance}>{position.AttachmentChain}");
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void TheLookupsGiveTheSameGlyphsWithoutTheirGapAndWithoutTheirSearches()
    {
        // Lookups of every type whose rules apply each other, on texts with long runs of the characters a lookup passes
        // over. The glyphs are those of the lookups that change them in place, and of the lookups that read every glyph
        // they pass over and mark every glyph a rule saw, whatever the ones before them did.
        var random = new Random(8642);
        var gap = new GlyphBuffer(FontResourceLimits.Default);
        var inPlace = new GlyphBuffer(FontResourceLimits.Default) { DisablesOutput = true };
        var everyGlyph = new GlyphBuffer(FontResourceLimits.Default) { ReadsEveryGlyph = true };
        var program = new byte[600];
        var changed = 0;
        for (var iteration = 0; iteration < 100; iteration++)
        {
            random.NextBytes(program);
            var builder = FontSamples.Boxes();
            foreach (var (tag, table) in FontLookupProgram.Write(program))
            {
                builder.RawTables[tag] = table;
            }

            var face = FontTestSupport.Load(builder).Face;
            for (var i = 0; i < 6; i++)
            {
                var bytes = new byte[random.Next(1, 40)];
                random.NextBytes(bytes);
                var text = FontLookupProgram.WriteText(bytes, longRun: 60);
                var error = Shape(gap, face, text, isRightToLeft: i % 2 != 0);
                Assert.Equal(error, Shape(inPlace, face, text, isRightToLeft: i % 2 != 0));
                if (error is not null || Shape(everyGlyph, face, text, isRightToLeft: i % 2 != 0) is not null)
                    continue;

                Assert.True(gap.Info.SequenceEqual(inPlace.Info, EqualityComparer<GlyphInfo>.Default), $"{iteration} {i}");
                Assert.True(gap.Positions.SequenceEqual(inPlace.Positions, EqualityComparer<GlyphPosition>.Default), $"{iteration} {i}");
                Assert.True(gap.Info.SequenceEqual(everyGlyph.Info, EqualityComparer<GlyphInfo>.Default), $"{iteration} {i}");
                Assert.True(gap.Positions.SequenceEqual(everyGlyph.Positions, EqualityComparer<GlyphPosition>.Default), $"{iteration} {i}");
                changed += gap.Length != text.Length ? 1 : 0;
            }
        }

        Assert.InRange(changed, 100, 600);

        static string? Shape(GlyphBuffer buffer, FontFace face, string text, bool isRightToLeft)
        {
            buffer.Clear();
            TextShaper.AddText(buffer, text);
            try
            {
                TextShaper.Shape(buffer, face, UnicodeScript.Latin, languages: [], isRightToLeft, features: []);
                return null;
            }
            catch (FontException exception)
            {
                return exception.Message;
            }
        }
    }

    [Theory]
    [InlineData('a')]
    [InlineData('\u200D')]
    [InlineData('\u0301')]
    public void ALongRunOfGlyphsTheLookupsPassOverIsReadOnce(char character)
    {
        // The rules start at the glyphs they also pass over, and look for a glyph that is at the end of the run, or that
        // the run does not have: each of them would read the run again.
        var builder = FontSamples.Boxes();
        builder.CharacterMap[0x200D] = FontSamples.ScaledH;
        builder.CharacterMap.Remove(0x00C1);
        int[] glyphs = [FontSamples.BoxA, FontSamples.Boxa, FontSamples.AcuteMark, FontSamples.ScaledH];
        int[] coverage = [1, glyphs.Length, .. glyphs];
        int[] coverageB = [1, 1, FontSamples.BoxB];
        int[] coverageC = [1, 1, FontSamples.BoxC];

        // Before C; after C; before B, which is at the end; after A, which is at the start: a lookup that replaces nothing.
        int[] Context(int backtrack, int lookahead, int[] around)
            => [3, backtrack, .. Enumerable.Repeat(20, backtrack), 1, 26, lookahead, .. Enumerable.Repeat(20, lookahead), 1, 0, 4, 0, .. around, .. coverage];
        var identity = Lookup(1, [1, 6, 0, .. coverage]);
        builder.RawTables["GSUB"] = CreateSubstitutions(
            [0, 1, 2, 3, 5],
            Lookup(6, Context(0, 1, coverageC)),
            Lookup(6, Context(1, 0, coverageC)),
            Lookup(6, Context(0, 1, coverageB)),
            Lookup(6, Context(1, 0, [1, 1, FontSamples.BoxA])),
            identity,

            // A lookup that ignores the marks, applied at each glyph by the rule of one that does not.
            Lookup(5, [3, 1, 1, 12, 0, 6, .. coverage]),
            LookupWithFlag(6, LayoutLookup.IgnoreMarks, Context(0, 1, coverageC)));

        // The kerning and the cursive attachment of the same glyphs.
        builder.RawTables["GPOS"] = CreateLayoutTable(
            "mark",
            [0, 1],
            Lookup(2, [1, 10 + 2 + 4, 4, 0, 1, 12, 0, 0, .. coverage]),
            Lookup(3, [1, 28, 4, 22, 22, 22, 22, 22, 22, 22, 22, 1, 10, 10, .. coverage]));
        var font = FontTestSupport.Load(builder);
        Assert.InRange(Count(8000), 1, 9 * Count(1000));

        // The glyphs are those of the searches that read every glyph.
        var text = "A" + new string(character, 1500) + "B";
        var expected = new GlyphBuffer(FontResourceLimits.Default) { ReadsEveryGlyph = true };
        TextShaper.AddText(expected, text);
        TextShaper.Shape(expected, font.Face, UnicodeScript.Latin, languages: [], isRightToLeft: false, features: []);
        var actual = Shape(font, text);
        Assert.True(expected.Info.SequenceEqual(actual.Info, EqualityComparer<GlyphInfo>.Default));
        Assert.True(expected.Positions.SequenceEqual(actual.Positions, EqualityComparer<GlyphPosition>.Default));

        // The searches that read every glyph would take minutes with this text.
        Assert.Equal(50_002, Shape(font, "A" + new string(character, 50_000) + "B").Length);

        long Count(int length) => CountOperations(font, "A" + new string(character, length) + "B", UnicodeScript.Latin);
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void APassThatRemovesAndInsertsGlyphsInAnOutputGivesTheGlyphsOfAPassInPlace()
    {
        // A is removed (an empty sequence), C becomes C B, and B C becomes D over the marks: the clusters of the glyphs
        // removed join their neighbors, through the glyphs the pass already wrote.
        var builder = FontSamples.Boxes();
        builder.RawTables["GSUB"] = CreateSequencesAndLigature();
        var face = FontTestSupport.Load(builder).Face;
        var random = new Random(42);
        var inPlace = new GlyphBuffer(FontResourceLimits.Default) { DisablesOutput = true };
        var output = new GlyphBuffer(FontResourceLimits.Default);
        const string Alphabet = "AAABBCCDa \u0301";
        Shape(output, "AB\u0301C", isRightToLeft: false);
        Assert.Equal([FontSamples.TriangleD, FontSamples.AcuteMark, FontSamples.BoxB], output.Info.ToArray().Select(info => info.Glyph));
        for (var iteration = 0; iteration < 200; iteration++)
        {
            var text = new string(Enumerable.Range(0, random.Next(1, iteration < 100 ? 8 : 400)).Select(_ => Alphabet[random.Next(Alphabet.Length)]).ToArray());
            Shape(inPlace, text, isRightToLeft: iteration % 2 != 0);
            Shape(output, text, isRightToLeft: iteration % 2 != 0);
            Assert.Equal(Format(inPlace), Format(output));
        }

        void Shape(GlyphBuffer buffer, string text, bool isRightToLeft)
        {
            buffer.Clear();
            TextShaper.AddText(buffer, text, 0);
            TextShaper.Shape(buffer, face, UnicodeScript.Latin, languages: [], isRightToLeft, features: []);
        }

        static string Format(GlyphBuffer buffer) => string.Join(' ', buffer.Info.ToArray().Select(info => string.Create(
            CultureInfo.InvariantCulture,
            $"{info.Glyph}={info.Cluster}:{info.Props},{info.Flags},{info.LigatureId},{info.LigatureComponent},{info.Mask}")));
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void TheOutputOfAPassChangesTheGlyphsAsTheyAreChangedInPlace()
    {
        // The changes a pass makes, at a cursor that moves forward, on clusters in any order (a model of a script
        // reorders glyphs) and with limits that a sequence can exceed: the glyphs, their clusters and the errors are
        // those of the same changes made in place.
        var random = new Random(7);
        for (var iteration = 0; iteration < 3000; iteration++)
        {
            var limits = new FontResourceLimits { MaxTextGlyphs = random.Next(4, 48) };
            var inPlace = new GlyphBuffer(limits);
            var output = new GlyphBuffer(limits);
            var length = random.Next(1, (int)Math.Min(limits.MaxTextGlyphs, 24) + 1);
            for (var i = 0; i < length; i++)
            {
                var cluster = random.Next(0, 6);
                inPlace.Add(i, cluster);
                output.Add(i, cluster);
            }

            output.BeginOutput();
            var current = 0;
            var cursor = 0;
            string? inPlaceError = null;
            string? outputError = null;
            while (cursor < length && inPlaceError is null && outputError is null)
            {
                switch (random.Next(5))
                {
                    case 0:
                        current++;
                        cursor++;
                        break;

                    case 1:
                        inPlace.Delete(current);
                        output.OutputDelete(cursor);
                        cursor++;
                        break;

                    case 2:
                        {
                            var count = random.Next(2, 5);
                            Span<GlyphInfo> copies = default;
                            try
                            {
                                inPlace.Resize(current, 1, count);
                            }
                            catch (FontResourceLimitException exception)
                            {
                                inPlaceError = Describe(exception);
                            }

                            try
                            {
                                copies = output.OutputSequence(cursor, count);
                            }
                            catch (FontResourceLimitException exception)
                            {
                                outputError = Describe(exception);
                            }

                            if (inPlaceError is not null || outputError is not null)
                                break;

                            for (var i = 0; i < count; i++)
                            {
                                inPlace.Info[current + i].Glyph = 100 + i;
                                copies[i].Glyph = 100 + i;
                            }

                            current += count;
                            cursor++;
                            break;
                        }

                    case 3:
                        {
                            // A ligature of the glyph at the cursor and some of the glyphs after it, with others between them.
                            var positions = new List<int> { cursor };
                            for (var i = cursor + 1; i < length && positions.Count < 4; i++)
                            {
                                if (random.Next(3) != 0)
                                {
                                    positions.Add(i);
                                }
                            }

                            var last = positions[^1];
                            var inPlacePositions = positions.Select(position => current + position - cursor).ToArray();
                            inPlace.MergeClusters(current, inPlacePositions[^1] + 1);
                            output.MergeOutputClusters(cursor, last + 1);
                            inPlace.Info[current].Glyph = 200;
                            output.Info[cursor].Glyph = 200;
                            if (positions.Count == 1)
                            {
                                current++;
                                cursor++;
                                break;
                            }

                            inPlace.Remove(inPlacePositions.AsSpan(1));
                            output.OutputLigature(positions.ToArray());
                            current = inPlacePositions[^1] - (positions.Count - 1) + 1;
                            cursor = last + 1;
                            break;
                        }

                    default:
                        {
                            var end = random.Next(cursor + 1, length + 1);
                            inPlace.MergeClusters(current, current + end - cursor);
                            output.MergeOutputClusters(cursor, end);
                            current++;
                            cursor++;
                            break;
                        }
                }
            }

            output.EndOutput();
            Assert.Equal(inPlaceError, outputError);
            Assert.Equal(Format(inPlace), Format(output));
        }

        static string Describe(FontResourceLimitException exception) => string.Create(CultureInfo.InvariantCulture, $"{exception.Limit} {exception.Requested}");

        static string Format(GlyphBuffer buffer) => string.Join(' ', buffer.Info.ToArray().Select(info => string.Create(CultureInfo.InvariantCulture, $"{info.Glyph}={info.Cluster}")));
    }

    /// <summary>
    /// Creates a GSUB table whose <c>ccmp</c> feature has two lookups: a multiple substitution that removes the box A,
    /// replaces the box B by itself and C by C B, then a ligature that ignores the marks and replaces B C by the
    /// triangle D.
    /// </summary>
    private static byte[] CreateSequencesAndLigature()
    {
        var table = new List<byte>();
        void UInt16(int value)
        {
            table.Add((byte)(value >> 8));
            table.Add((byte)value);
        }

        // The header, the script list (the default script, whose default language system has the feature 0) at 10,
        // the feature list at 30, the lookup list at 46.
        UInt16(1);
        UInt16(0);
        UInt16(10);
        UInt16(30);
        UInt16(46);
        UInt16(1);
        table.AddRange("DFLT"u8.ToArray());
        UInt16(8);
        UInt16(4);
        UInt16(0);
        UInt16(0);
        UInt16(0xFFFF);
        UInt16(1);
        UInt16(0);

        // The feature list: ccmp, with the lookups 0 and 1.
        UInt16(1);
        table.AddRange("ccmp"u8.ToArray());
        UInt16(8);
        UInt16(0);
        UInt16(2);
        UInt16(0);
        UInt16(1);

        // The lookup list: the lookup 0 is 6 bytes after it, the lookup 1 48 bytes after it.
        UInt16(2);
        UInt16(6);
        UInt16(48);

        // The multiple substitution: its sequences at 12, 14 and 18, its coverage table at 24.
        UInt16(2);
        UInt16(0);
        UInt16(1);
        UInt16(8);
        UInt16(1);
        UInt16(24);
        UInt16(3);
        UInt16(12);
        UInt16(14);
        UInt16(18);
        UInt16(0);
        UInt16(1);
        UInt16(FontSamples.BoxB);
        UInt16(2);
        UInt16(FontSamples.BoxC);
        UInt16(FontSamples.BoxB);
        UInt16(1);
        UInt16(3);
        UInt16(FontSamples.BoxA);
        UInt16(FontSamples.BoxB);
        UInt16(FontSamples.BoxC);

        // The ligature substitution, which ignores the marks: its ligature set at 8, its coverage table at 18.
        UInt16(4);
        UInt16(LayoutLookup.IgnoreMarks);
        UInt16(1);
        UInt16(8);
        UInt16(1);
        UInt16(18);
        UInt16(1);
        UInt16(8);
        UInt16(1);
        UInt16(4);
        UInt16(FontSamples.TriangleD);
        UInt16(2);
        UInt16(FontSamples.BoxC);
        UInt16(1);
        UInt16(1);
        UInt16(FontSamples.BoxB);
        return [.. table];
    }

    [Fact]
    public void ALookupAppliesAtTheGlyphsALookupBeforeItInItsStageMade()
    {
        // The lookups of a stage that apply at none of the glyphs of a run are passed over: the glyphs the lookups
        // before them made are glyphs of the run.
        var builder = FontSamples.Boxes();
        builder.RawTables["GSUB"] = FontTestSupport.BuildSingleSubstitutions(("ccmp", FontSamples.BoxA, FontSamples.BoxB), ("ccmp", FontSamples.BoxB, FontSamples.BoxC));
        var buffer = Shape(FontTestSupport.Load(builder), "AA");
        Assert.Equal([FontSamples.BoxC, FontSamples.BoxC], buffer.Info.ToArray().Select(info => info.Glyph));
    }

    [Fact]
    public void TheSubtablesOfTheLookupsOfARunAreLimited()
    {
        // A font can make three lookups of thirty thousand subtables with a few bytes: every offset is the same one.
        var font = FontTestSupport.Load(CreateFontWithSubtables(lookupCount: 3, subtableCount: 30000));
        var exception = Assert.Throws<InvalidFontException>(() => Shape(font, "A"));
        Assert.Contains("unreasonable amount of work", exception.Message, StringComparison.Ordinal);

        // Two of them are within what a font can have.
        font = FontTestSupport.Load(CreateFontWithSubtables(lookupCount: 2, subtableCount: 30000));
        Assert.Equal(1, Shape(font, "A").Length);
    }

    [Theory]
    [InlineData(UnicodeScript.Latin, "DFLT", "ccmp")]
    [InlineData(UnicodeScript.Devanagari, "dev2", "blwf")]
    public void AFeatureThatALanguageSystemRepeatsIsReadOnce(UnicodeScript script, string scriptTag, string feature)
    {
        // A language system that names one feature 6,000 times, which has 6,000 lookups: 36 million indexes of lookups,
        // 4 bytes or more each, in a font of 40 KB.
        var builder = FontSamples.Boxes();
        builder.RawTables["GSUB"] = CreateLayoutTable(new int[6000], [(feature, Enumerable.Range(0, 6000).ToArray())], [.. Enumerable.Repeat(SingleSubstitution(FontSamples.BoxA, FontSamples.BoxB), 6000)], scriptTag: scriptTag);
        var face = FontTestSupport.Load(builder).Face;
        var buffer = new GlyphBuffer(FontResourceLimits.Default);
        TextShaper.AddText(buffer, "A");
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        TextShaper.Shape(buffer, face, script, languages: [], isRightToLeft: false, []);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - allocated, 0, 8 << 20);
        Assert.Equal(1, buffer.Length);
    }

    [Fact]
    public void TheLookupsOfTheFeaturesOfARunAreLimited()
    {
        // The features are different ones that share one list of lookups.
        var feature = ("ccmp", Enumerable.Repeat(0, 1000).ToArray());
        byte[][] lookups = [SingleSubstitution(FontSamples.BoxA, FontSamples.BoxB)];
        var builder = FontSamples.Boxes();
        builder.RawTables["GSUB"] = CreateLayoutTable([.. Enumerable.Range(0, 60)], [.. Enumerable.Repeat(feature, 60)], lookups);
        Assert.Equal(FontSamples.BoxB, Shape(FontTestSupport.Load(builder), "A").Info[0].Glyph);

        builder.RawTables["GSUB"] = CreateLayoutTable([.. Enumerable.Range(0, 100)], [.. Enumerable.Repeat(feature, 100)], lookups);
        var font = FontTestSupport.Load(builder);
        var exception = Assert.Throws<InvalidFontException>(() => Shape(font, "A"));
        Assert.Contains("unreasonable number of lookups", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheConditionsOfTheFeatureVariationsAreLimited()
    {
        // The records share one set of 300 conditions, whose last one does not hold for the default instance.
        (int Minimum, int Maximum)[] conditions = [.. Enumerable.Repeat((-0x4000, 0x4000), 299), (0x2000, 0x4000)];
        byte[][] lookups = [SingleSubstitution(FontSamples.VariableA, FontSamples.VariableB), SingleSubstitution(FontSamples.VariableA, FontSamples.VariableC)];
        var builder = FontSamples.Variable();
        builder.RawTables["GSUB"] = CreateLayoutTable([0], [("ccmp", [0])], lookups, CreateFeatureVariations(recordCount: 200, conditions, new() { [0] = [1] }));
        var font = FontTestSupport.Load(builder);
        Assert.Equal(FontSamples.VariableB, Shape(font, "A").Info[0].Glyph);
        Assert.Equal(FontSamples.VariableC, ShapeWith(cache: null, font.Face.WithCoordinates([900 << 16, 100 << 16]), "A").Info[0].Glyph);

        builder.RawTables["GSUB"] = CreateLayoutTable([0], [("ccmp", [0])], lookups, CreateFeatureVariations(recordCount: 300, conditions, new() { [0] = [1] }));
        font = FontTestSupport.Load(builder);
        var exception = Assert.Throws<InvalidFontException>(() => Shape(font, "A"));
        Assert.Contains("unreasonable number of conditions", exception.Message, StringComparison.Ordinal);
        Assert.Throws<InvalidFontException>(() => { _ = LayoutQueries.GetSingleSubstitution(font.Face, ShapingFeature.ToTag("ccmp"), FontSamples.VariableA, LayoutQueries.DefaultScript); });
    }

    [Theory]
    [InlineData(null)]
    [InlineData(20)]
    public void TheKerningOfACacheIsTheOneOfTheLookups(int? maxPairs)
    {
        // Two groups of lookups that kern pairs, with a lookup that is not one between them: every pair of forty glyphs,
        // which the second group moves when their first glyph is one of thirty-five.
        const int GlyphCount = 40;
        var (builder, first) = CreateFontWithIdeographs(GlyphCount);
        builder.RawTables["GPOS"] = CreateLayoutTable(
            [0],
            [("kern", [0, 1, 2, 3])],
            [
                PairAdjustment(first, GlyphCount, second => -second),
                PairAdjustment(first, GlyphCount / 2, second => second % 3),
                SingleAdjustment(first + 1, 7),
                PairAdjustment(first, 35, second => second % 2 * 11),
            ]);
        var face = FontTestSupport.Load(builder).Face;
        var text = CreateIdeographs(20_000, GlyphCount);
        var expected = GetPositions(ShapeWith(cache: null, face, text));
        var cache = maxPairs is { } value ? new ShapingCache { MaxKerningPairs = value } : new ShapingCache();
        for (var run = 0; run < 2; run++)
        {
            Assert.Equal(expected, GetPositions(ShapeWith(cache, face, text)));
        }

        var kerning = GetPlan(cache, face).PairKerning;
        Assert.NotNull(kerning);
        Assert.Equal(maxPairs ?? ((GlyphCount * GlyphCount) + (35 * GlyphCount)), kerning.PairCount);

        static (int, int, int, bool)[] GetPositions(GlyphBuffer buffer)
            => [.. Enumerable.Range(0, buffer.Length).Select(i => (buffer.Info[i].Glyph, buffer.Positions[i].XAdvance, buffer.Positions[i].XOffset, buffer.Info[i].IsUnsafeToBreak))];
    }

    [Fact]
    public void TheMemoryOfTheKerningOfAPlanIsLimited()
    {
        // The pairs of four groups, together, are more than what is kept.
        const int GlyphCount = 200;
        var (builder, first) = CreateFontWithIdeographs(GlyphCount);
        var kern = PairAdjustment(first, GlyphCount, second => -second);
        var other = SingleAdjustment(first, 1);
        builder.RawTables["GPOS"] = CreateLayoutTable([0], [("kern", [0, 1, 2, 3, 4, 5, 6])], [kern, other, kern, other, kern, other, kern]);
        var face = FontTestSupport.Load(builder).Face;
        var text = CreateIdeographs(12_000, GlyphCount);
        var cache = new ShapingCache();
        Assert.Equal(Format(ShapeWith(cache: null, face, text)), Format(ShapeWith(cache, face, text)));
        var plan = GetPlan(cache, face);
        Assert.NotNull(plan.PairKerning);
        Assert.Equal(PairKerningCache.MaxPairs, plan.PairKerning.PairCount);
        Assert.InRange(plan.PairKerning.RetainedMemory, PairKerningCache.MaxPairs * 24, 2 << 20);
        Assert.InRange(plan.RetainedMemory, plan.PairKerning.RetainedMemory, 3 << 20);

        // A fifth group: the lookups are applied without the cache.
        builder.RawTables["GPOS"] = CreateLayoutTable([0], [("kern", [0, 1, 2, 3, 4, 5, 6, 7, 8])], [kern, other, kern, other, kern, other, kern, other, kern]);
        face = FontTestSupport.Load(builder).Face;
        cache = new ShapingCache();
        Assert.Equal(Format(ShapeWith(cache: null, face, text)), Format(ShapeWith(cache, face, text)));
        Assert.Null(GetPlan(cache, face).PairKerning);
    }

    [Fact]
    public void ThePairsNoLookupKernsAreNotKept()
    {
        var (builder, first) = CreateFontWithIdeographs(20);
        builder.RawTables["GPOS"] = CreateLayoutTable([0], [("kern", [0])], [PairAdjustment(first, 1, _ => -50)]);
        var face = FontTestSupport.Load(builder).Face;
        var cache = new ShapingCache();
        _ = ShapeWith(cache, face, "\u4E05\u4E06\u4E07\u4E08\u4E05\u4E09");
        Assert.Equal(0, GetPlan(cache, face).PairKerning!.PairCount);
        _ = ShapeWith(cache, face, "\u4E00\u4E06\u4E07\u4E00\u4E06\u4E00");
        Assert.Equal(1, GetPlan(cache, face).PairKerning!.PairCount);
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(3, true)]
    public void TheSubtablesOfTheKerningLookupsAreLimitedWithACacheToo(int lookupCount, bool fails)
    {
        // The kerning lookups are next to each other, or each one in a group of its own.
        var kern = PairAdjustment(FontSamples.BoxA, 1, _ => -50, subtableCount: 30000);
        var other = SingleAdjustment(FontSamples.BoxB, 1);
        foreach (var lookups in new byte[][][] { [.. Enumerable.Repeat(kern, lookupCount)], [.. Enumerable.Repeat<byte[][]>([kern, other], lookupCount).SelectMany(pair => pair)] })
        {
            var builder = FontSamples.Boxes();
            builder.RawTables["GPOS"] = CreateLayoutTable([0], [("kern", [.. Enumerable.Range(0, lookups.Length)])], lookups);
            var face = FontTestSupport.Load(builder).Face;
            var cache = new ShapingCache();
            foreach (var text in new[] { "A", "C", "AA" })
            {
                foreach (var current in new[] { null, cache, cache })
                {
                    if (fails)
                    {
                        Assert.Throws<InvalidFontException>(() => { _ = ShapeWith(current, face, text); });
                    }
                    else
                    {
                        var expected = text is "C" ? 768 : text is "A" ? 1024 : 1024 - (50 * lookupCount);
                        Assert.Equal(expected, ShapeWith(current, face, text).Positions[0].XAdvance);
                    }
                }
            }
        }
    }

    [Theory]
    [InlineData(new int[] { 1, 0 })]
    [InlineData(new int[] { 1, 5, 3, 7, 255, 256, 600 })]
    [InlineData(new int[] { 1, 3, 9, 4, 12 })]
    [InlineData(new int[] { 1, 3, 9, 9, 12 })]
    [InlineData(new int[] { 2, 3, 0, 4, 0, 250, 300, 5, 1000, 1000, 65534 })]
    [InlineData(new int[] { 2, 2, 10, 20, 0, 15, 30, 11 })]
    [InlineData(new int[] { 2, 2, 20, 10, 0, 40, 50, 11 })]
    [InlineData(new int[] { 2, 2, 40, 50, 0, 10, 20, 11 })]
    [InlineData(new int[] { 1, 4, 3, 7 })]
    [InlineData(new int[] { 2, 2, 10, 20, 0 })]
    [InlineData(new int[] { 3, 1, 5 })]
    public void TheCoverageCacheGivesTheIndexesOfTheSearch(int[] words)
    {
        // The table: its format, its count, then glyphs or ranges, some out of order or overlapping, some truncated
        var table = new byte[(words.Length * 2) + 2];
        for (var i = 0; i < words.Length; i++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(2 + (i * 2)), (ushort)words[i]);
        }

        var cache = new CoverageCache(CreateDigests(), offset: 2);

        // A cache whose digests have no memory left for its pages, and one whose digests have no work left to check
        // the order of the table, look the glyphs up in the table.
        var withoutMemory = CreateDigests();
        Assert.True(withoutMemory.TryReserve(withoutMemory.RemainingMemory));
        var withoutPages = new CoverageCache(withoutMemory, offset: 2);
        var withoutWork = CreateDigests();
        Assert.True(withoutWork.TryCharge(withoutWork.RemainingWork));
        var withoutOrder = new CoverageCache(withoutWork, offset: 2);
        for (var glyph = 0; glyph < 1100; glyph++)
        {
            var expected = Find(() => LayoutCommon.GetCoverage(table, 2, glyph));
            Assert.Equal(expected, Find(() => cache.Get(table, glyph)));
            Assert.Equal(expected, Find(() => withoutPages.Get(table, glyph)));
            Assert.Equal(expected, Find(() => withoutOrder.Get(table, glyph)));
        }

        Assert.Equal(0, withoutMemory.RemainingMemory);

        static string Find(Func<int> lookup)
        {
            try
            {
                return lookup().ToString(CultureInfo.InvariantCulture);
            }
            catch (InvalidFontException)
            {
                return "invalid";
            }
        }
    }

    [Fact]
    public void AnIncompleteCoverageTableDoesNotFailAtEachGlyph()
    {
        // The table declares four glyphs and has three: the search gives the index of the second one without reading
        // the last one. A font can have thousands of such tables, and a text comes back to them at each glyph.
        byte[] table = [0, 0, 0, 1, 0, 4, 0, 1, 0, 2, 0, 3];
        var cache = new CoverageCache(CreateDigests(), offset: 2);
        var exceptions = CountExceptions(() =>
        {
            for (var i = 0; i < 100; i++)
            {
                Assert.Equal(1, cache.Get(table, 2));
            }
        });
        Assert.Equal(0, exceptions);
    }

    [Fact]
    public void AnIncompleteClassDefinitionDoesNotFailAtEachGlyph()
    {
        // The classes of the first ten glyphs of the 200 the table declares.
        var table = new List<byte> { 0, 1, 0, 0, 0, 12, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 200 };
        table.AddRange(Enumerable.Range(0, 10).SelectMany(_ => new byte[] { 0, 1 }));
        var builder = FontSamples.Boxes();
        builder.RawTables["GDEF"] = [.. table];
        var font = FontTestSupport.Load(builder);
        var expected = Format(Shape(Boxes, "AB"));
        var exceptions = CountExceptions(() =>
        {
            for (var i = 0; i < 20; i++)
            {
                Assert.Equal(expected, Format(Shape(font, "AB")));
            }
        });
        Assert.InRange(exceptions, 0, 1);
    }

    [Fact]
    public void TheCoverageCachesKeepTheMemoryOfThePagesThatCoverGlyphs()
    {
        // A coverage table of the glyphs 1 to 3, at the offset 2 of a table.
        byte[] table = [0, 0, 0, 1, 0, 3, 0, 1, 0, 2, 0, 3];
        var digests = CreateDigests();
        var memory = digests.RemainingMemory;
        var cache = digests.GetCoverage(2);
        Assert.NotNull(cache);
        Assert.Equal(memory - CoverageCache.Size, digests.RemainingMemory);

        // A page without glyph of the table is the shared empty page: only the directory up to it is kept.
        var directory = ((60_000 >> 8) + 1) * IntPtr.Size;
        Assert.Equal(LayoutCommon.NotCovered, cache.Get(table, 60_000));
        Assert.Equal(memory - CoverageCache.Size - directory, digests.RemainingMemory);
        Assert.Equal(2, cache.Get(table, 3));
        Assert.Equal(memory - CoverageCache.Size - directory - CoverageCache.PageSize, digests.RemainingMemory);

        // Once the memory is spent, no other cache is made: the glyphs are looked up in their table.
        Assert.True(digests.TryReserve(digests.RemainingMemory));
        Assert.Null(digests.GetCoverage(4));
        Assert.Same(cache, digests.GetCoverage(2));
        Assert.Equal(1, cache.Get(table, 2));
    }

    [Fact]
    public void TheLookupsAtOneOffsetShareTheirDigests()
    {
        // Two thousand lookups that are one lookup of a thousand subtables, which are one subtable whose coverage has
        // a hundred glyphs: the subtables are read once, and the coverage once.
        var font = FontTestSupport.Load(CreateFontWithSubtables(lookupCount: 2000, subtableCount: 1000, coverageCount: 100));
        var digests = ShapingCache.Create(font.Face, isPositioning: false);
        var work = digests.RemainingWork;
        var digest = digests.Get(0, out var subtables);
        Assert.True(digest.MayContain(FontSamples.BoxB));
        Assert.NotNull(subtables);
        Assert.True(digests.IsSimpleSubstitution(0));
        Assert.Equal(work - 1000 - 100, digests.RemainingWork);
        for (var i = 1; i < 2000; i++)
        {
            Assert.Equal(digest, digests.Get(i, out var others));
            Assert.Same(subtables, others);
            Assert.True(digests.IsSimpleSubstitution(i));
        }

        Assert.Equal(work - 1000 - 100, digests.RemainingWork);
    }

    [Fact]
    public void TheDigestOfASharedCoverageIsKeptOnlyWhileTheMemoryAllowsIt()
    {
        // Once the memory is spent, the digest of the coverage the subtables share is not kept: the coverage is read
        // for each subtable, and the digest is the same.
        var font = FontTestSupport.Load(CreateFontWithSubtables(lookupCount: 1, subtableCount: 1000, coverageCount: 100));
        var expected = ShapingCache.Create(font.Face, isPositioning: false).Get(0, out _);
        var digests = ShapingCache.Create(font.Face, isPositioning: false);
        Assert.True(digests.TryReserve(digests.RemainingMemory));
        var work = digests.RemainingWork;
        Assert.Equal(expected, digests.Get(0, out var subtables));
        Assert.Null(subtables);
        Assert.Equal(work - 1000 - (1000 * 100), digests.RemainingWork);
        Assert.Equal(0, digests.RemainingMemory);
    }

    [Fact]
    public void ALookupWhoseDigestIsRefusedTheWorkIsTriedAtEveryGlyph()
    {
        var builder = FontSamples.Boxes();
        builder.KerningPairs.Clear();
        builder.RawTables["GSUB"] = FontTestSupport.BuildSingleSubstitutions(("ccmp", FontSamples.BoxA, FontSamples.BoxC));
        var font = FontTestSupport.Load(builder);

        var digests = ShapingCache.Create(font.Face, isPositioning: false);
        Assert.True(digests.TryCharge(digests.RemainingWork));
        Assert.Equal(GlyphDigest.All, digests.Get(0, out var subtables));
        Assert.Null(subtables);
        Assert.True(digests.IsSimpleSubstitution(0));

        // The digests of a cache whose work is spent give the glyphs the other digests give.
        var cache = new ShapingCache();
        var exhausted = cache.GetDigests(font.Face, isPositioning: false);
        Assert.True(exhausted.TryCharge(exhausted.RemainingWork));
        Assert.True(exhausted.TryReserve(exhausted.RemainingMemory));
        var buffer = new GlyphBuffer(FontResourceLimits.Default);
        TextShaper.AddText(buffer, "ABAB");
        TextShaper.Shape(buffer, font.Face, UnicodeScript.Latin, languages: [], isRightToLeft: false, [], cache: cache);
        Assert.Equal(Format(Shape(font, "ABAB")), Format(buffer));
        Assert.Equal(FontSamples.BoxC, buffer.Info[0].Glyph);
    }

    [Fact]
    public void AShapingCacheKeepsABoundedNumberOfPlansOfAFont()
    {
        var cache = new ShapingCache();
        var face = Boxes.Face;
        var first = cache.GetPlan(face, UnicodeScript.Latin, [], isRightToLeft: false, isVertical: false, [new ShapingFeature("ss01", 0)]);
        Assert.Same(first, cache.GetPlan(face, UnicodeScript.Latin, [], isRightToLeft: false, isVertical: false, [new ShapingFeature("ss01", 0)]));
        for (var value = 1; value < ShapingCache.MaxPlans; value++)
        {
            _ = cache.GetPlan(face, UnicodeScript.Latin, [], isRightToLeft: false, isVertical: false, [new ShapingFeature("ss01", value)]);
        }

        Assert.Same(first, cache.GetPlan(face, UnicodeScript.Latin, [], isRightToLeft: false, isVertical: false, [new ShapingFeature("ss01", 0)]));

        // One more setting starts again from no plan.
        _ = cache.GetPlan(face, UnicodeScript.Latin, [], isRightToLeft: false, isVertical: false, [new ShapingFeature("ss01", ShapingCache.MaxPlans)]);
        Assert.NotSame(first, cache.GetPlan(face, UnicodeScript.Latin, [], isRightToLeft: false, isVertical: false, [new ShapingFeature("ss01", 0)]));
    }

    [Fact]
    public void AShapingCacheKeepsTheFacesUsedLast()
    {
        // The instances of a variable font are faces of their own: an animation of the weight has any number of them.
        var cache = new ShapingCache();
        var font = FontTestSupport.Load(FontSamples.Variable()).Face;
        var faces = Enumerable.Range(0, ShapingCache.MaxFaces + 1).Select(i => font.WithCoordinates([(101 + (i % 299)) << 16, (100 + (i / 299)) << 16])).ToArray();
        var first = GetPlan(cache, faces[0]);
        var second = GetPlan(cache, faces[1]);
        foreach (var face in faces.AsSpan(2..^1))
        {
            _ = GetPlan(cache, face);
        }

        Assert.Equal(ShapingCache.MaxFaces, cache.FaceCount);
        Assert.Same(first, GetPlan(cache, faces[0]));

        // One more face: the one used the longest ago is dropped, which is not the first one.
        var last = GetPlan(cache, faces[^1]);
        Assert.Equal(ShapingCache.MaxFaces, cache.FaceCount);
        Assert.Same(last, GetPlan(cache, faces[^1]));
        Assert.Same(first, GetPlan(cache, faces[0]));
        Assert.NotSame(second, GetPlan(cache, faces[1]));

        // A face that was dropped is shaped as before.
        var expected = Format(ShapeWith(cache: null, faces[2], "ABC"));
        Assert.Equal(expected, Format(ShapeWith(cache, faces[2], "ABC")));
    }

    [Fact]
    public void TheValuesOfTheFeaturesThatShareALookupAreNotMixed()
    {
        // The lookup of ccmp, liga and salt replaces the glyph of A by one of three alternates.
        var builder = FontSamples.Boxes();
        var lookup = CreateLookup(3, subtableCount: 1, [1, 16, 1, 8, 3, FontSamples.BoxB, FontSamples.BoxC, FontSamples.BoxA, 1, 1, FontSamples.BoxA]);
        builder.RawTables["GSUB"] = CreateLayoutTable([0, 1, 2], [("ccmp", [0]), ("liga", [0]), ("salt", [0])], [lookup]);
        var face = FontTestSupport.Load(builder).Face;

        Assert.Equal([FontSamples.BoxB, FontSamples.BoxB, FontSamples.BoxB], ShapeWith());

        // A feature set for a part of the text, or for none of it, has its own bits in the masks.
        Assert.Equal([FontSamples.BoxB, FontSamples.BoxB, FontSamples.BoxB], ShapeWith(new ShapingFeature(ShapingFeature.ToTag("ccmp"), 0, 3, 4)));
        Assert.Equal([FontSamples.BoxB, FontSamples.BoxB, FontSamples.BoxB], ShapeWith(new ShapingFeature(ShapingFeature.ToTag("ccmp"), 0, 1, 2)));
        Assert.Equal([FontSamples.BoxB, FontSamples.BoxC, FontSamples.BoxB], ShapeWith(new ShapingFeature(ShapingFeature.ToTag("salt"), 2, 1, 2)));
        Assert.Equal([FontSamples.BoxC, FontSamples.BoxC, FontSamples.BoxC], ShapeWith(new ShapingFeature("salt", 2), new ShapingFeature(ShapingFeature.ToTag("ccmp"), 1, 1, 2)));
        Assert.Equal([FontSamples.BoxA, FontSamples.BoxC, FontSamples.BoxA], ShapeWith(new ShapingFeature(ShapingFeature.ToTag("salt"), 2, 1, 2), new ShapingFeature("ccmp", 0), new ShapingFeature("liga", 0)));

        int[] ShapeWith(params ShapingFeature[] features)
        {
            var buffer = new GlyphBuffer(FontResourceLimits.Default);
            TextShaper.AddText(buffer, "AAA");
            TextShaper.Shape(buffer, face, UnicodeScript.Latin, languages: [], isRightToLeft: false, features);
            return buffer.Info.ToArray().Select(info => info.Glyph).ToArray();
        }
    }

    [Fact]
    public void AShapingCacheKeepsALimitedMemory()
    {
        // The settings of a run are kept in its plan: 8 MiB each here.
        var features = new ShapingFeature[512 << 10];
        var cache = new ShapingCache();
        var font = FontTestSupport.Load(FontSamples.Variable()).Face;
        for (var i = 0; i < 12; i++)
        {
            _ = cache.GetPlan(font.WithCoordinates([(401 + i) << 16, 100 << 16]), UnicodeScript.Latin, [], isRightToLeft: false, isVertical: false, features);
        }

        Assert.InRange(cache.FaceCount, 7, 9);

        // The plans of one font do not take more than their share.
        cache = new ShapingCache();
        for (var i = 0; i < 7; i++)
        {
            features[0] = new ShapingFeature("ss01", i);
            _ = cache.GetPlan(font, UnicodeScript.Latin, [], isRightToLeft: false, isVertical: false, features);
        }

        Assert.InRange(cache.GetPlanMemory(font), 8 << 20, ShapingCache.MaxPlanMemory + (9 << 20));
    }

    [Fact]
    public void TheAnswersOfAnIndicFontAreCountedInThePlan()
    {
        // Each consonant is asked with the virama; the glyphs of the text are what the font answers about.
        var builder = FontSamples.Boxes();
        builder.CharacterMap[0x0915] = FontSamples.BoxA;
        builder.CharacterMap[0x0916] = FontSamples.BoxB;
        builder.CharacterMap[0x094D] = FontSamples.BoxC;
        builder.RawTables["GSUB"] = CreateLayoutTable([0], [("blwf", [0])], [SingleSubstitution(FontSamples.BoxA, FontSamples.BoxB)], scriptTag: "dev2");
        var face = FontTestSupport.Load(builder).Face;
        var cache = new ShapingCache();
        var buffer = new GlyphBuffer(FontResourceLimits.Default);
        TextShaper.AddText(buffer, "\u0915\u094D\u0916");
        TextShaper.Shape(buffer, face, UnicodeScript.Devanagari, languages: [], isRightToLeft: false, [], cache: cache);
        var plan = cache.GetPlan(face, UnicodeScript.Devanagari, [], isRightToLeft: false, isVertical: false, []);
        Assert.NotNull(plan.Indic);
        Assert.InRange(plan.Indic.AnswerCount, 2, 64);
        Assert.InRange(plan.Indic.RetainedMemory, 1, plan.RetainedMemory);
        Assert.InRange(plan.Indic.QueryMemory, 1, IndicShaper.MaxQueryMemory);
    }

    [Fact]
    public void TheGlyphsOfAQuestionOfTheIndicModelAreNotKeptWhenTheFontMultipliesThem()
    {
        // The font is asked what it does with a consonant and the virama: it replaces the consonant by 20,000 glyphs.
        var builder = FontSamples.Boxes();
        builder.CharacterMap[0x0915] = FontSamples.BoxA;
        builder.CharacterMap[0x0916] = FontSamples.BoxB;
        builder.CharacterMap[0x094D] = FontSamples.BoxC;
        builder.RawTables["GSUB"] = CreateLayoutTable([0], [("blwf", [0])], [MultipleSubstitution(FontSamples.BoxA, 20_000)], scriptTag: "dev2");
        var face = FontTestSupport.Load(builder).Face;
        var cache = new ShapingCache();
        var buffer = new GlyphBuffer(FontResourceLimits.Default);
        TextShaper.AddText(buffer, "\u0915\u094D\u0916\u094D\u0915");
        TextShaper.Shape(buffer, face, UnicodeScript.Devanagari, languages: [], isRightToLeft: false, [], cache: cache);
        var plan = cache.GetPlan(face, UnicodeScript.Devanagari, [], isRightToLeft: false, isVertical: false, []);
        Assert.NotNull(plan.Indic);
        Assert.InRange(plan.Indic.AnswerCount, 2, 64);
        Assert.InRange(plan.Indic.QueryMemory, 0, IndicShaper.MaxQueryMemory);
        Assert.InRange(cache.GetPlanMemory(face), 1, 64 * 1024);
    }

    [Fact]
    public void TheMarksThatFollowABaseAreEachPlacedOnIt()
    {
        var font = FontTestSupport.Load(CreateMarkToBaseFont());
        var single = Shape(font, "B́");
        Assert.Equal(2, single.Length);
        Assert.NotEqual(0, single.Positions[1].XOffset);

        // Thousands of marks after one base: each is placed as the only one would be, without walking back over the
        // marks before it.
        var buffer = Shape(font, "B" + string.Concat(Enumerable.Repeat("́", 20_000)) + "B́");
        Assert.Equal(20_003, buffer.Length);
        for (var i = 1; i < buffer.Length; i++)
        {
            var expected = i == 20_001 ? single.Positions[0] : single.Positions[1];
            Assert.Equal(expected.XOffset, buffer.Positions[i].XOffset);
            Assert.Equal(expected.YOffset, buffer.Positions[i].YOffset);
            Assert.Equal(expected.XAdvance, buffer.Positions[i].XAdvance);
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void TheMarksOfABaseAreAttachedAsEachOneAlone()
    {
        // Bases followed by runs of marks, in clusters of any order: the positions and the glyphs that are unsafe to break
        // are the ones of each mark attached on its own, as GlyphBuffer.MarkUnsafeToBreak marks them.
        var font = FontTestSupport.Load(CreateMarkToBaseFont());
        var face = font.Face;
        var random = new Random(42);
        var buffer = new GlyphBuffer(FontResourceLimits.Default);
        var marks = new List<bool>();
        for (var run = 0; run < 40; run++)
        {
            var count = random.Next(0, 3) == 0 ? random.Next(30, 120) : random.Next(0, 6);
            for (var i = 0; i <= count; i++)
            {
                marks.Add(i > 0);
            }
        }

        foreach (var isMark in marks)
        {
            buffer.Add(isMark ? 0x0301 : 'B', random.Next(0, marks.Count));
            ref var info = ref buffer.Info[^1];
            info.Glyph = isMark ? FontSamples.AcuteMark : FontSamples.BoxB;
            info.Mask = uint.MaxValue;
            info.Category = isMark ? UnicodeCategory.NonSpacingMark : UnicodeCategory.UppercaseLetter;
        }

        buffer.StartShaping();
        buffer.CreatePositions();
        for (var i = 0; i < buffer.Length; i++)
        {
            buffer.Positions[i].XAdvance = marks[i] ? 7 : 512;
            buffer.Positions[i].YAdvance = marks[i] ? 3 : 0;
        }

        var clusters = buffer.Info.ToArray().Select(info => info.Cluster).ToArray();
        var advances = buffer.Positions.ToArray();
        var applier = new LayoutApplier(buffer, face);
        applier.SetGlyphClasses();
        applier.Begin(face.Gpos!, face.GposData, isPositioning: true, isRightToLeft: false, digests: ShapingCache.Create(face, isPositioning: true));
        applier.ApplyLookup(0, uint.MaxValue);
        LayoutApplier.FinishPositions(buffer.Positions, isRightToLeft: false);

        var unsafeToBreak = new bool[marks.Count];
        var lastBase = -1;
        for (var i = 0; i < marks.Count; i++)
        {
            if (!marks[i])
            {
                lastBase = i;
                Assert.Equal(0, buffer.Positions[i].XOffset);
                continue;
            }

            if (lastBase < 0)
                continue;

            var minimum = clusters.AsSpan(lastBase, i + 1 - lastBase).ToArray().Min();
            for (var j = lastBase; j <= i; j++)
            {
                unsafeToBreak[j] |= clusters[j] != minimum;
            }

            int x = 0, y = 0;
            for (var j = lastBase; j < i; j++)
            {
                x += advances[j].XAdvance;
                y += advances[j].YAdvance;
            }

            Assert.Equal(200 - (-50) - x, buffer.Positions[i].XOffset);
            Assert.Equal(700 - 10 - y, buffer.Positions[i].YOffset);
        }

        for (var i = 0; i < marks.Count; i++)
        {
            Assert.Equal(unsafeToBreak[i], buffer.Info[i].IsUnsafeToBreak);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void TheOffsetsOfAttachedGlyphsAreCompletedFromTheGlyphTheyAreAttachedTo(bool isRightToLeft)
    {
        // Marks attached to glyphs near and far before them, some to other marks, and glyphs attached by their exits: the
        // positions are the ones of adding the advances between each glyph and the glyph it is attached to.
        var random = new Random(7);
        var positions = new GlyphPosition[2000];
        for (var i = 0; i < positions.Length; i++)
        {
            positions[i] = new GlyphPosition { XAdvance = random.Next(-100, 1000), YAdvance = random.Next(-50, 50), XOffset = random.Next(-300, 300), YOffset = random.Next(-300, 300) };
            if (i > 0 && random.Next(0, 3) > 0)
            {
                positions[i].AttachmentType = random.Next(0, 5) == 0 ? GlyphPosition.CursiveAttachment : GlyphPosition.MarkAttachment;
                positions[i].AttachmentChain = -(random.Next(0, 4) == 0 ? random.Next(1, Math.Min(i, 300) + 1) : random.Next(1, Math.Min(i, 3) + 1));
            }
        }

        // The completion of the positions as it was written first, one advance at a time.
        var expected = positions.ToArray();
        for (var i = 0; i < expected.Length; i++)
        {
            Resolve(expected, i, 0, isRightToLeft);
        }

        LayoutApplier.FinishPositions(positions, isRightToLeft);
        Assert.Equal(expected, positions);

        static void Resolve(GlyphPosition[] positions, int index, int depth, bool isRightToLeft)
        {
            ref var position = ref positions[index];
            var chain = position.AttachmentChain;
            if (chain == 0)
                return;

            var type = position.AttachmentType;
            position.AttachmentChain = 0;
            var parent = index + chain;
            if ((uint)parent >= (uint)positions.Length || depth > 64)
                return;

            Resolve(positions, parent, depth + 1, isRightToLeft);
            if (type == GlyphPosition.CursiveAttachment)
            {
                position.YOffset += positions[parent].YOffset;
                return;
            }

            position.XOffset += positions[parent].XOffset;
            if (isRightToLeft)
            {
                for (var i = parent + 1; i <= index; i++)
                {
                    position.XOffset += positions[i].XAdvance;
                    position.YOffset += positions[i].YAdvance;
                }
            }
            else
            {
                for (var i = parent; i < index; i++)
                {
                    position.XOffset -= positions[i].XAdvance;
                    position.YOffset -= positions[i].YAdvance;
                }
            }
        }
    }

    /// <summary>
    /// Creates a font whose <c>ccmp</c> feature has lookups that all are the same table, which has subtables that all
    /// are the same single substitution: it replaces the box B, and the glyphs after it up to the size of its coverage,
    /// by themselves.
    /// </summary>
    private static FontBuilder CreateFontWithSubtables(int lookupCount, int subtableCount, int coverageCount = 1)
    {
        var table = new List<byte>();
        void UInt16(int value)
        {
            table.Add((byte)(value >> 8));
            table.Add((byte)value);
        }

        // The header, then the script list: the default script, whose default language system has one feature.
        var featureList = 10 + 20;
        var lookupList = featureList + 12 + (lookupCount * 2);
        UInt16(1);
        UInt16(0);
        UInt16(10);
        UInt16(featureList);
        UInt16(lookupList);
        UInt16(1);
        table.AddRange("DFLT"u8.ToArray());
        UInt16(8);
        UInt16(4);
        UInt16(0);
        UInt16(0);
        UInt16(0xFFFF);
        UInt16(1);
        UInt16(0);

        // The feature list: ccmp, with the lookups.
        UInt16(1);
        table.AddRange("ccmp"u8.ToArray());
        UInt16(8);
        UInt16(0);
        UInt16(lookupCount);
        for (var i = 0; i < lookupCount; i++)
        {
            UInt16(i);
        }

        // The lookup list: every lookup is the same table, and every subtable of it the same one.
        UInt16(lookupCount);
        for (var i = 0; i < lookupCount; i++)
        {
            UInt16(2 + (lookupCount * 2));
        }

        UInt16(1);
        UInt16(0);
        UInt16(subtableCount);
        for (var i = 0; i < subtableCount; i++)
        {
            UInt16(6 + (subtableCount * 2));
        }

        // A single substitution, format 1: the glyphs of the coverage, plus zero.
        UInt16(1);
        UInt16(6);
        UInt16(0);
        UInt16(1);
        UInt16(coverageCount);
        for (var i = 0; i < coverageCount; i++)
        {
            UInt16(FontSamples.BoxB + i);
        }

        var builder = FontSamples.Boxes();
        builder.RawTables["GSUB"] = [.. table];
        return builder;
    }

    /// <summary>
    /// Creates a GSUB or GPOS table with one script, whose default language system has some of the features. The
    /// lists of lookups, the lookups and the parts of the feature variations that are the same object are written once.
    /// </summary>
    private static byte[] CreateLayoutTable(int[] systemFeatures, (string Tag, int[] Lookups)[] features, byte[][] lookups, byte[]? featureVariations = null, string scriptTag = "DFLT")
    {
        var scriptList = WriteWords([1, .. TagWords(scriptTag), 8, 4, 0, 0, 0xFFFF, systemFeatures.Length, .. systemFeatures]);
        var featureTables = WriteShared(features.Select(feature => feature.Lookups), 2 + (features.Length * 6), feature => WriteWords([0, feature.Length, .. feature]), out var featureOffsets);
        byte[] featureList = [.. WriteWords([features.Length, .. features.SelectMany((feature, i) => (int[])[.. TagWords(feature.Tag), featureOffsets[i]])]), .. featureTables];
        var lookupTables = WriteShared(lookups, 2 + (lookups.Length * 2), lookup => lookup, out var lookupOffsets);
        byte[] lookupList = [.. WriteWords([lookups.Length, .. lookupOffsets]), .. lookupTables];
        const int HeaderSize = 14;
        var featureListOffset = HeaderSize + scriptList.Length;
        var lookupListOffset = featureListOffset + featureList.Length;
        var variationsOffset = featureVariations is null ? 0 : lookupListOffset + lookupList.Length;
        return
        [
            .. WriteWords([1, 1, HeaderSize, featureListOffset, lookupListOffset, variationsOffset >> 16, variationsOffset & 0xFFFF]),
            .. scriptList,
            .. featureList,
            .. lookupList,
            .. featureVariations ?? [],
        ];

        static int[] TagWords(string tag) => [(tag[0] << 8) | tag[1], (tag[2] << 8) | tag[3]];

        static byte[] WriteShared<T>(IEnumerable<T> values, int offset, Func<T, byte[]> write, out int[] offsets)
            where T : class
        {
            var result = new List<byte>();
            var written = new Dictionary<object, int>(ReferenceEqualityComparer.Instance);
            var positions = new List<int>();
            foreach (var value in values)
            {
                if (!written.TryGetValue(value, out var position))
                {
                    position = offset + result.Count;
                    written.Add(value, position);
                    result.AddRange(write(value));
                }

                positions.Add(position);
            }

            offsets = [.. positions];
            return [.. result];
        }
    }

    /// <summary>
    /// Creates the feature variations of a layout table: records that share one set of conditions on the first axis, as
    /// 2.14 numbers, and the lists of lookups of the features they replace.
    /// </summary>
    private static byte[] CreateFeatureVariations(int recordCount, (int Minimum, int Maximum)[] conditions, Dictionary<int, int[]> replacements)
    {
        var set = 8 + (recordCount * 8);
        var substitutions = set + 2 + (conditions.Length * 12);
        var words = new List<int> { 1, 0, 0, recordCount };
        for (var i = 0; i < recordCount; i++)
        {
            words.AddRange([set >> 16, set & 0xFFFF, substitutions >> 16, substitutions & 0xFFFF]);
        }

        words.Add(conditions.Length);
        for (var i = 0; i < conditions.Length; i++)
        {
            words.AddRange([0, 2 + (conditions.Length * 4) + (i * 8)]);
        }

        foreach (var (minimum, maximum) in conditions)
        {
            words.AddRange([1, 0, minimum & 0xFFFF, maximum & 0xFFFF]);
        }

        words.AddRange([1, 0, replacements.Count]);
        var offset = 6 + (replacements.Count * 6);
        foreach (var (feature, lookups) in replacements)
        {
            words.AddRange([feature, 0, offset]);
            offset += 4 + (lookups.Length * 2);
        }

        foreach (var lookups in replacements.Values)
        {
            words.AddRange([0, lookups.Length, .. lookups]);
        }

        return WriteWords([.. words]);
    }

    /// <summary>Creates a lookup that replaces a glyph by another one, whose subtables are all the same one.</summary>
    private static byte[] SingleSubstitution(int from, int to, int subtableCount = 1)
        => CreateLookup(1, subtableCount, [2, 8, 1, to, 1, 1, from]);

    /// <summary>Creates a lookup that adds a value to the advance of glyphs that follow each other from one (GPOS type 1).</summary>
    private static byte[] SingleAdjustment(int glyph, int value)
        => CreateLookup(1, subtableCount: 1, [1, 8, 4, value & 0xFFFF, 1, 1, glyph]);

    /// <summary>
    /// Creates a lookup that adds a value to the advance of the first glyph of pairs (GPOS type 2, format 2): the first
    /// glyphs follow each other, and the value depends on the second glyph, counted from the first of them.
    /// </summary>
    private static byte[] PairAdjustment(int first, int count, Func<int, int> getValue, int subtableCount = 1)
    {
        // The class of each second glyph is its number plus one: the class 0 is the one of the other glyphs.
        const int SecondCount = 200;
        var values = Enumerable.Range(0, SecondCount).Select(second => getValue(second) & 0xFFFF).ToArray();
        var coverage = 16 + ((SecondCount + 1) * 2);
        var firstClasses = coverage + 10;
        var secondClasses = firstClasses + 6;
        return CreateLookup(
            2,
            subtableCount,
            [2, coverage, 4, 0, firstClasses, secondClasses, 1, SecondCount + 1, 0, .. values, 2, 1, first, first + count - 1, 0, 1, 0, 0, 1, first, SecondCount, .. Enumerable.Range(1, SecondCount)]);
    }

    private static byte[] CreateLookup(int type, int subtableCount, int[] subtable)
        => WriteWords([type, 0, subtableCount, .. Enumerable.Repeat(6 + (subtableCount * 2), subtableCount), .. subtable]);

    private static byte[] WriteWords(int[] words)
    {
        var result = new byte[words.Length * 2];
        for (var i = 0; i < words.Length; i++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(i * 2), checked((ushort)words[i]));
        }

        return result;
    }

    /// <summary>Creates a font with glyphs for the first ideographs, without legacy kerning.</summary>
    private static (FontBuilder Builder, int FirstGlyph) CreateFontWithIdeographs(int count)
    {
        var builder = FontSamples.Boxes();
        builder.KerningPairs.Clear();
        var first = builder.AddGlyph(FontGlyph.Empty(1000), 0x4E00);
        for (var i = 1; i < count; i++)
        {
            _ = builder.AddGlyph(FontGlyph.Empty(1000), 0x4E00 + i);
        }

        return (builder, first);
    }

    /// <summary>Creates a text of the first ideographs in an order without a short period, so that it has most of their pairs.</summary>
    private static string CreateIdeographs(int length, int count) => string.Create(length, count, (span, count) =>
    {
        var state = 42u;
        foreach (ref var c in span)
        {
            state = (state * 1103515245) + 12345;
            c = (char)(0x4E00 + ((state >> 16) % (uint)count));
        }
    });

    private static GlyphBuffer ShapeWith(ShapingCache? cache, FontFace face, string text, params ShapingFeature[] features)
    {
        var buffer = new GlyphBuffer(FontResourceLimits.Default);
        TextShaper.AddText(buffer, text);
        TextShaper.Shape(buffer, face, UnicodeScript.Latin, languages: [], isRightToLeft: false, features, cache: cache);
        return buffer;
    }

    /// <summary>Gets the plan of the runs of <see cref="ShapeWith"/> without features.</summary>
    private static TextShaper.Plan GetPlan(ShapingCache cache, FontFace face) => cache.GetPlan(face, UnicodeScript.Latin, [], isRightToLeft: false, isVertical: false, []);

    /// <summary>Counts the exceptions of the library that an action throws, caught or not.</summary>
    private static int CountExceptions(Action action)
    {
        var count = 0;
        var thread = Environment.CurrentManagedThreadId;
        void OnException(object? sender, System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs e)
        {
            if (Environment.CurrentManagedThreadId == thread && e.Exception is InvalidFontException)
            {
                count++;
            }
        }

        AppDomain.CurrentDomain.FirstChanceException += OnException;
        try
        {
            action();
        }
        finally
        {
            AppDomain.CurrentDomain.FirstChanceException -= OnException;
        }

        return count;
    }

    /// <summary>Creates the digests of the lookups of the GSUB table of a font.</summary>
    private static LookupDigests CreateDigests() => ShapingCache.Create(FontTestSupport.Load(CreateFontWithSubtables(lookupCount: 1, subtableCount: 1)).Face, isPositioning: false);

    /// <summary>
    /// Creates a font whose <c>mark</c> feature places the acute accent on the box B: the anchor of the B is at
    /// (200, 700), the one of the accent at (-50, 10).
    /// </summary>
    private static FontBuilder CreateMarkToBaseFont()
    {
        var table = new List<byte>();
        void UInt16(int value)
        {
            table.Add((byte)(value >> 8));
            table.Add((byte)value);
        }

        // The header, the script list (the default script, whose default language system has one feature), the feature
        // list (mark, with one lookup) and the lookup list.
        UInt16(1);
        UInt16(0);
        UInt16(10);
        UInt16(30);
        UInt16(44);
        UInt16(1);
        table.AddRange("DFLT"u8.ToArray());
        UInt16(8);
        UInt16(4);
        UInt16(0);
        UInt16(0);
        UInt16(0xFFFF);
        UInt16(1);
        UInt16(0);
        UInt16(1);
        table.AddRange("mark"u8.ToArray());
        UInt16(8);
        UInt16(0);
        UInt16(1);
        UInt16(0);
        UInt16(1);
        UInt16(4);

        // The lookup: one mark-to-base subtable at 56.
        UInt16(4);
        UInt16(0);
        UInt16(1);
        UInt16(8);

        // The subtable: its coverage tables, one class of marks, the mark array and the base array.
        UInt16(1);
        UInt16(12);
        UInt16(18);
        UInt16(1);
        UInt16(24);
        UInt16(36);
        UInt16(1);
        UInt16(1);
        UInt16(FontSamples.AcuteMark);
        UInt16(1);
        UInt16(1);
        UInt16(FontSamples.BoxB);
        UInt16(1);
        UInt16(0);
        UInt16(6);
        UInt16(1);
        UInt16(-50 & 0xFFFF);
        UInt16(10);
        UInt16(1);
        UInt16(4);
        UInt16(1);
        UInt16(200);
        UInt16(700);

        var builder = FontSamples.Boxes();
        builder.KerningPairs.Clear();
        builder.RawTables["GPOS"] = [.. table];
        return builder;
    }

    private static GlyphInfo[] ParseCodePoints(string text)
    {
        return text.Split(' ').Select(item => new GlyphInfo { CodePoint = int.Parse(item, NumberStyles.HexNumber, CultureInfo.InvariantCulture) }).ToArray();
    }

    /// <summary>Gives each syllable as the letter of its kind and its length.</summary>
    private static string FormatSyllables(GlyphInfo[] info, string kinds)
    {
        var result = new List<string>();
        for (var start = 0; start < info.Length;)
        {
            var end = start + 1;
            while (end < info.Length && info[end].Syllable == info[start].Syllable)
            {
                end++;
            }

            result.Add(string.Create(CultureInfo.InvariantCulture, $"{kinds[info[start].Syllable & 0x0F]}{end - start}"));
            start = end;
        }

        return string.Join(' ', result);
    }

    /// <summary>Creates the glyphs of a text given as code points, with a font that has a box for each and for the dotted circle.</summary>
    private static GlyphBuffer CreateBuffer(string text, out Font font)
    {
        var codePoints = ParseCodePoints(text);
        var builder = FontSamples.Boxes();
        foreach (var item in codePoints)
        {
            builder.CharacterMap[item.CodePoint] = FontSamples.BoxA;
        }

        builder.CharacterMap[0x25CC] = FontSamples.BoxA;
        font = FontTestSupport.Load(builder);
        var buffer = new GlyphBuffer(FontResourceLimits.Default);
        foreach (var item in codePoints)
        {
            buffer.Add(item.CodePoint, 0);
            buffer.Info[^1].Mask = 1;
        }

        return buffer;
    }

    /// <summary>
    /// Cuts copies of a text given as code points into syllables and reorders them with the model of its script, with a
    /// font that has a box for each character and for the dotted circle. Each glyph is in a cluster of its own, with a
    /// mask that tells its place in the text.
    /// </summary>
    private static GlyphInfo[] ReorderSyllables(UnicodeScript script, string text, int count)
    {
        var codePoints = ParseCodePoints(text);
        var builder = FontSamples.Boxes();
        foreach (var item in codePoints)
        {
            builder.CharacterMap[item.CodePoint] = FontSamples.BoxA;
        }

        builder.CharacterMap[0x25CC] = FontSamples.BoxA;
        var font = FontTestSupport.Load(builder);
        var buffer = new GlyphBuffer(FontResourceLimits.Default);
        for (var copy = 0; copy < count; copy++)
        {
            for (var i = 0; i < codePoints.Length; i++)
            {
                buffer.Add(codePoints[i].CodePoint, buffer.Length);
                buffer.Info[^1].Mask = 1u << i;
                buffer.Info[^1].Category = UnicodeProperties.GetGeneralCategory(codePoints[i].CodePoint);
            }
        }

        switch (script)
        {
            case UnicodeScript.Devanagari or UnicodeScript.Malayalam:
                IndicShaper.FindSyllables(buffer.Info);
                new IndicShaper(font.Face, script, ShapingFeature.ToTag("xxx2"), firstBit: 5, digests: null, _ => []).ReorderBeforeBasicForms(buffer);
                break;
            case UnicodeScript.Khmer:
                KhmerShaper.FindSyllables(buffer.Info);
                KhmerShaper.Reorder(buffer, font.Face, firstBit: 5, hasCfar: false);
                break;
            case UnicodeScript.Myanmar:
                MyanmarShaper.FindSyllables(buffer.Info);
                MyanmarShaper.Reorder(buffer, font.Face);
                break;
            default:
                UniversalShaper.FindSyllables(buffer.Info);
                UniversalShaper.Reorder(buffer, font.Face);
                break;
        }

        return buffer.Info.ToArray();
    }

    private static string FormatSyllableGlyphs(IEnumerable<GlyphInfo> glyphs)
    {
        return string.Join(' ', glyphs.Select(glyph => string.Create(CultureInfo.InvariantCulture, $"{glyph.CodePoint:X4}={glyph.Cluster}/{glyph.Syllable:X2}/{glyph.Mask}/{glyph.SyllableCategory}")));
    }

    private static string FormatCodePoints(GlyphBuffer buffer)
    {
        return string.Join(' ', buffer.Info.ToArray().Select(glyph => glyph.CodePoint.ToString("X4", CultureInfo.InvariantCulture)));
    }

    /// <summary>Gives the code point, the component and the cluster of each glyph.</summary>
    private static string FormatGlyphs(GlyphBuffer buffer)
    {
        return string.Join(' ', buffer.Info.ToArray().Select(glyph => string.Create(CultureInfo.InvariantCulture, $"{glyph.CodePoint:X4}/{glyph.LigatureComponent}={glyph.Cluster}")));
    }

    private static GlyphBuffer Copy(GlyphBuffer buffer)
    {
        var copy = new GlyphBuffer(FontResourceLimits.Default);
        foreach (var glyph in buffer.Info)
        {
            copy.Add(glyph.CodePoint, glyph.Cluster);
            copy.Info[^1] = glyph;
        }

        return copy;
    }

    /// <summary>Cuts a text into the syllables of a model of complex scripts and gives the syllable of each character.</summary>
    private static byte[] FindSyllables(string model, GlyphInfo[] text, long maxSteps)
    {
        var info = text.Select(glyph => new GlyphInfo { CodePoint = glyph.CodePoint, Category = UnicodeProperties.GetGeneralCategory(glyph.CodePoint) }).ToArray();
        switch (model)
        {
            case "Indic":
                IndicShaper.FindSyllables(info, maxSteps);
                break;

            case "Khmer":
                KhmerShaper.FindSyllables(info, maxSteps);
                break;

            case "Myanmar":
                MyanmarShaper.FindSyllables(info, maxSteps);
                break;

            default:
                UniversalShaper.FindSyllables(info, maxSteps);
                break;
        }

        return [.. info.Select(glyph => glyph.Syllable)];
    }

    /// <summary>Shapes a text in the order of its characters and gives the glyphs with their clusters.</summary>
    private static string Clusters(Font font, string text, UnicodeScript script)
    {
        var buffer = new GlyphBuffer(FontResourceLimits.Default);
        TextShaper.AddText(buffer, text);
        TextShaper.Shape(buffer, font.Face, script, languages: [], isRightToLeft: false, []);
        return string.Join(' ', buffer.Info.ToArray().Select(glyph => string.Create(CultureInfo.InvariantCulture, $"{glyph.Glyph}={glyph.Cluster}")));
    }

    /// <summary>Shapes a text in the order of its characters and gives the identifiers of the glyphs.</summary>
    private static string Glyphs(Font font, string text, UnicodeScript script)
    {
        var buffer = new GlyphBuffer(FontResourceLimits.Default);
        TextShaper.AddText(buffer, text);
        TextShaper.Shape(buffer, font.Face, script, languages: [], isRightToLeft: false, []);
        return string.Join(' ', buffer.Info.ToArray().Select(glyph => glyph.Glyph));
    }

    private static Font LoadWithMorx(params FontMorxSubtable[] subtables)
    {
        var builder = FontSamples.Boxes();
        builder.KerningPairs.Clear();
        builder.RawTables["morx"] = FontAatWriter.WriteMorx([new FontMorxChain(1, [], subtables)]);
        return FontTestSupport.Load(builder);
    }

    private static GlyphBuffer Shape(Font font, string text, params ShapingFeature[] features)
    {
        var buffer = new GlyphBuffer(FontResourceLimits.Default);
        TextShaper.AddText(buffer, text);
        TextShaper.Shape(buffer, font.Face, UnicodeScript.Latin, languages: [], isRightToLeft: false, features);
        return buffer;
    }

    /// <summary>Formats glyphs as <c>glyph=cluster@xOffset,yOffset+advance</c>; the offset is omitted when it is zero.</summary>
    private static string Format(GlyphBuffer buffer)
    {
        var result = new StringBuilder();
        for (var i = 0; i < buffer.Length; i++)
        {
            var position = buffer.Positions[i];
            result.Append(i > 0 ? "|" : "").Append(CultureInfo.InvariantCulture, $"{buffer.Info[i].Glyph}={buffer.Info[i].Cluster}");
            if (position.XOffset != 0 || position.YOffset != 0)
            {
                result.Append(CultureInfo.InvariantCulture, $"@{position.XOffset},{position.YOffset}");
            }

            result.Append(CultureInfo.InvariantCulture, $"+{position.XAdvance}");
        }

        return result.ToString();
    }
}
