using System.Buffers.Binary;
using Meziantou.Framework.Imaging.CorpusGenerator.Common;
using Meziantou.Framework.Imaging.Drawing;
using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.Imaging.TestHarness.Fixtures;
using Meziantou.Framework.Imaging.Typography;

namespace Meziantou.Framework.Imaging.Tests;

/// <summary>
/// The instances of a variable font: the expected values are computed by hand from the description of the synthetic
/// fonts (<see cref="FontSamples.Variable"/> and <see cref="FontSamples.VariableCharstrings"/>). The same fonts, and
/// real ones, are compared with the reference readers in <c>Conformance/FontConformanceTests</c>.
/// </summary>
public sealed class FontVariationTests
{
    private static Font Variable { get; } = FontTestSupport.Load(FontSamples.Variable());

    private static Font VariableWithoutMetrics { get; } = FontTestSupport.Load(FontSamples.Variable(withAdvanceVariations: false));

    private static Font VariableCharstrings { get; } = FontTestSupport.Load(FontSamples.VariableCharstrings());

    [Fact]
    public void AVariableFontDescribesItsAxesAndItsNamedInstances()
    {
        var font = Variable;
        Assert.Equal(
            ["wght (Weight): 100 to 900, 400 by default", "wdth (Width): 50 to 200, 100 by default"],
            font.VariationAxes.Select(axis => axis.ToString()));
        Assert.All(font.VariationAxes, axis => Assert.False(axis.IsHidden));
        Assert.Equal([new FontVariationSetting("wght", 400), new FontVariationSetting("wdth", 100)], font.Variations);
        Assert.Equal(400, font.Weight);

        Assert.Equal(["Light", "Bold", "Wide"], font.NamedInstances.Select(instance => instance.Name));
        Assert.Equal([null, "MeziantouVariable-Bold", null], font.NamedInstances.Select(instance => instance.PostScriptName));
        Assert.Equal([new FontVariationSetting("wght", 900), new FontVariationSetting("wdth", 100)], font.NamedInstances[1].Settings);
        Assert.Equal("Bold", font.NamedInstances[1].ToString());

        // A font that does not vary has no axis, and is its only instance.
        var boxes = FontTestSupport.Load(FontSamples.Boxes());
        Assert.Empty(boxes.VariationAxes);
        Assert.Empty(boxes.NamedInstances);
        Assert.Empty(boxes.Variations);
        Assert.Same(boxes, boxes.WithVariations(new FontVariationSetting("wght", 700)));

        // An axis the font hides, and one without name: its tag stands for it.
        var builder = FontSamples.Variable();
        builder.Axes[1] = new FontAxisDefinition("TEST", -1, 0, 1, "", IsHidden: true);
        var hidden = FontTestSupport.Load(builder);
        Assert.Equal("TEST (TEST): -1 to 1, 0 by default", hidden.VariationAxes[1].ToString());
        Assert.True(hidden.VariationAxes[1].IsHidden);
    }

    [Fact]
    public void AnInstanceHasAValueForEachAxis()
    {
        var font = Variable;
        var bold = font.WithVariations(new FontVariationSetting("wght", 900));
        Assert.Equal([new FontVariationSetting("wght", 900), new FontVariationSetting("wdth", 100)], bold.Variations);
        Assert.Equal(900, bold.Weight);
        Assert.Same(font.VariationAxes, bold.VariationAxes);
        Assert.Same(font.NamedInstances, bold.NamedInstances);
        Assert.Equal("Meziantou Variable", bold.FamilyName);
        Assert.Equal(font.GlyphCount, bold.GlyphCount);

        // A value outside the range of its axis is brought to the nearest end; a tag the font does not have is
        // ignored; the last value of an axis is the one that is used.
        Assert.Equal((double[])[900, 50], Values(font.WithVariations(new FontVariationSetting("wght", 2000), new FontVariationSetting("wdth", -1e9))));
        Assert.Equal((double[])[400, 100], Values(font.WithVariations(new FontVariationSetting("slnt", -10))));
        Assert.Equal((double[])[700, 100], Values(font.WithVariations(new FontVariationSetting("wght", 300), new FontVariationSetting("wght", 700))));
        Assert.Equal((double[])[650.5, 100], Values(font.WithVariations(new FontVariationSetting("wght", 650.5))));

        // An axis that is not named is at its default, whatever the font the instance is asked to.
        Assert.Equal((double[])[400, 200], Values(bold.WithVariations(new FontVariationSetting("wdth", 200))));
        Assert.Equal((double[])[400, 100], Values(bold.WithVariations()));
        Assert.Equal(400, bold.WithVariations().Weight);

        // A named instance.
        Assert.Equal((double[])[900, 100], Values(font.WithVariations(font.NamedInstances[1])));
        Assert.Equal((double[])[400, 200], Values(bold.WithVariations(font.NamedInstances[2])));
        Assert.Throws<ArgumentNullException>(() => font.WithVariations((FontNamedInstance)null!));

        Assert.Throws<ArgumentNullException>(() => new FontVariationSetting(null!, 1));
        Assert.Throws<ArgumentException>(() => new FontVariationSetting("wgh", 1));
        Assert.Throws<ArgumentException>(() => new FontVariationSetting("wghé", 1));
        Assert.Throws<ArgumentException>(() => new FontVariationSetting("wght", double.NaN));
        Assert.Throws<ArgumentException>(() => new FontVariationSetting("wght", double.PositiveInfinity));
        Assert.Equal("\"wght\" 650.5", new FontVariationSetting("wght", 650.5).ToString());
        Assert.Equal("    ", default(FontVariationSetting).Tag);
        Assert.True(new FontVariationSetting("wght", 1) == new FontVariationSetting("wght", 1));
        Assert.True(new FontVariationSetting("wght", 1) != new FontVariationSetting("wdth", 1));

        static double[] Values(Font font) => [.. font.Variations.Select(setting => setting.Value)];
    }

    [Fact]
    public void AnInstanceOfAFontOfManyAxesFindsTheAxisOfEachSetting()
    {
        // 2,000 axes, and two more that have the same tag: the axes are found by their tag, not compared with each
        // setting, and a setting gives its value to every axis of its tag.
        var builder = FontSamples.Boxes();
        for (var i = 0; i < 2000; i++)
        {
            builder.Axes.Add(new FontAxisDefinition("x" + i.ToString("x3", CultureInfo.InvariantCulture), 0, 0, 1000, ""));
        }

        builder.Axes.Add(new FontAxisDefinition("same", 0, 0, 1000, ""));
        builder.Axes.Add(new FontAxisDefinition("same", 0, 0, 1000, ""));
        var font = FontTestSupport.Load(builder);
        var settings = Enumerable.Range(0, 2000).Select(i => new FontVariationSetting("x" + i.ToString("x3", CultureInfo.InvariantCulture), i % 1000)).Append(new FontVariationSetting("same", 7)).ToArray();
        var instance = font.WithVariations(settings);
        Assert.Equal(2002, instance.Variations.Count);
        for (var i = 0; i < 2000; i++)
        {
            Assert.Equal(i % 1000, instance.Variations[i].Value);
        }

        Assert.Equal(7, instance.Variations[2000].Value);
        Assert.Equal(7, instance.Variations[2001].Value);
        Assert.Equal(0, font.WithVariations(new FontVariationSetting("x001", 5), new FontVariationSetting("x002", 6)).Variations[0].Value);
    }

    [Theory]
    [InlineData("wght=900", "M80,0L80,700L560,700L560,0L80,0Z", 640)]
    [InlineData("wght=100", "M130,0L130,700L470,700L470,0L130,0Z", 560)]

    // The avar table maps the middle of the heavier half of the axis to a quarter, and three quarters to 0.625.
    [InlineData("wght=650", "M95,0L95,700L515,700L515,0L95,0Z", 610)]
    [InlineData("wght=775", "M87.5,0L87.5,700L537.5,700L537.5,0L87.5,0Z", 625)]
    [InlineData("wdth=200", "M100,0L100,700L900,700L900,0L100,0Z", 1000)]
    [InlineData("wdth=50", "M100,0L100,700L300,700L300,0L100,0Z", 400)]
    [InlineData("wdth=150", "M100,0L100,700L700,700L700,0L100,0Z", 800)]

    // The region of the corner applies with the product of what each axis gives: 1, then 0.625 x 0.5.
    [InlineData("wght=900,wdth=200", "M80,0L80,700L1010,700L1010,0L80,0Z", 1090)]
    [InlineData("wght=775,wdth=150", "M87.5,0L87.5,700L753.125,700L753.125,0L87.5,0Z", 841)]

    // The other side of the default: the regions of the heavier weights do not apply.
    [InlineData("wght=250,wdth=75", "M115,0L115,700L385,700L385,0L115,0Z", 480)]
    public void TheDeltasOfEveryPointAreScaledByTheirRegion(string variations, string outline, int advance)
    {
        foreach (var font in (Font[])[Variable, VariableWithoutMetrics])
        {
            var instance = FontTestSupport.WithVariations(font, variations);
            Assert.Equal(outline, FontTestSupport.GetOutline(instance, FontSamples.VariableA, decimals: 3));
            Assert.Equal(advance, instance.Face.GetAdvanceWidth(FontSamples.VariableA));

            // F uses the metrics of A, its first component.
            Assert.Equal(advance, instance.Face.GetAdvanceWidth(FontSamples.VariableF));
        }
    }

    [Theory]

    // Version 2 of the avar table: the normalized weight gets -0.25 where the weight and the width are both at their
    // greatest and +0.5 where the width is the narrowest; the normalized width gets +0.125 in the first region.
    // Heaviest and widest: the weight becomes 0.75, and the width stays at 1, the end of its range.
    [InlineData("wght=900,wdth=200", "M85,0L85,700L982.5,700L982.5,0L85,0Z", 1068)]

    // Narrowest: the weight, at its default, becomes 0.5. Heaviest and narrowest: it stays at 1.
    [InlineData("wdth=50", "M90,0L90,700L330,700L330,0L90,0Z", 420)]
    [InlineData("wght=900,wdth=50", "M80,0L80,700L360,700L360,0L80,0Z", 440)]

    // Between: the pairs of the weight give 0.25, and the width is 0.5; the first region applies with their product,
    // 0.125. The weight becomes 0.25 - 512/16384 and the width 0.5 + 256/16384.
    [InlineData("wght=650,wdth=150", "M95.625,0L95.625,700L725.015,700L725.015,0L95.625,0Z", 821)]

    // Lightest, and half way to the narrowest: the weight becomes -1 + 0.25.
    [InlineData("wght=100,wdth=75", "M122.5,0L122.5,700L377.5,700L377.5,0L122.5,0Z", 470)]

    // One axis away from its default: no region of the table applies.
    [InlineData("wght=900", "M80,0L80,700L560,700L560,0L80,0Z", 640)]
    [InlineData("wdth=200", "M100,0L100,700L900,700L900,0L100,0Z", 1000)]
    public void TheValueOfAnAxisCanDependOnTheOtherAxes(string variations, string outline, int advance)
    {
        var instance = FontTestSupport.WithVariations(FontTestSupport.Load(FontSamples.Variable(withAxisVariations: true)), variations);
        Assert.Equal(outline, FontTestSupport.GetOutline(instance, FontSamples.VariableA, decimals: 3));
        Assert.Equal(advance, instance.Face.GetAdvanceWidth(FontSamples.VariableA));
    }

    [Fact]
    public void TheItemsOfTheAxesAreInTheirOrderWithoutAnIndexMap()
    {
        // Without delta set index map, the first item of the store is the weight and the second one the width: the
        // heaviest and widest instance keeps its weight, 1, and its width becomes 0.75.
        var builder = FontSamples.Variable(withAxisVariations: true);
        builder.AxisVariationMap = null;
        var instance = FontTestSupport.WithVariations(FontTestSupport.Load(builder), "wght=900,wdth=200");
        Assert.Equal("M80,0L80,700L897.5,700L897.5,0L80,0Z", FontTestSupport.GetOutline(instance, FontSamples.VariableA, decimals: 3));
        Assert.Equal(978, instance.Face.GetAdvanceWidth(FontSamples.VariableA));

        // A table of version 2 without store only has its pairs.
        var tables = builder.BuildTables();
        var avar = (byte[])tables["avar"].Clone();
        avar.AsSpan(avar.Length - FontVariationWriter.WriteStore(builder.AxisVariations!, 2).Length - 4, 4).Clear();
        var withoutStore = Font.Load(FontBuilder.WriteSfnt(new SortedDictionary<string, byte[]>(tables, StringComparer.Ordinal) { ["avar"] = avar }));
        Assert.Equal(1090, FontTestSupport.WithVariations(withoutStore, "wght=900,wdth=200").Face.GetAdvanceWidth(FontSamples.VariableA));

        // A store that is cut is an error when an instance is made, not when the font is loaded.
        var truncated = Font.Load(FontBuilder.WriteSfnt(new SortedDictionary<string, byte[]>(tables, StringComparer.Ordinal) { ["avar"] = tables["avar"][..^10] }));
        Assert.Throws<InvalidImageContentException>(() => FontTestSupport.WithVariations(truncated, "wght=900,wdth=200"));
    }

    [Fact]
    public void ThePointsWithoutDeltaFollowTheOnesThatHaveOne()
    {
        foreach (var font in (Font[])[Variable, VariableWithoutMetrics])
        {
            // B: two corners have a delta, (50, 500) by (0, +100) and (450, 0) by (+80, 0). The corner (50, 0) is at
            // the smallest coordinates of the two: it takes the horizontal delta of the first one and the vertical
            // delta of the second one, which are zero. The corner (450, 500) takes the two others.
            var bold = FontTestSupport.WithVariations(font, "wght=900");
            Assert.Equal("M50,0L50,600L530,600L530,0L50,0Z", FontTestSupport.GetOutline(bold, FontSamples.VariableB, decimals: 3));
            Assert.Equal(580, bold.Face.GetAdvanceWidth(FontSamples.VariableB));

            // C: (0, 0) stays and (600, 600) moves by (+200, +100). The points between them around the contour are
            // interpolated where their coordinate is between the two, and take the delta of the nearest one elsewhere.
            var wide = FontTestSupport.WithVariations(font, "wdth=200");
            Assert.Equal("M0,0L0,700L400,700L800,700L800,0L400,0L0,0Z", FontTestSupport.GetOutline(wide, FontSamples.VariableC, decimals: 3));
            Assert.Equal(900, wide.Face.GetAdvanceWidth(FontSamples.VariableC));
            var narrow = FontTestSupport.WithVariations(font, "wdth=50");
            Assert.Equal("M0,0L0,600L250,600L500,600L500,0L250,0L0,0Z", FontTestSupport.GetOutline(narrow, FontSamples.VariableC, decimals: 3));
            Assert.Equal(600, narrow.Face.GetAdvanceWidth(FontSamples.VariableC));

            // D: the control point of the curve of the first contour is the only point with a delta: the whole
            // contour moves with it, and the second contour, which has none, stays.
            Assert.Equal(
                "M100,100L100,500Q300,700 500,500L500,100L100,100ZM200,100L400,100L400,300L200,300L200,100Z",
                FontTestSupport.GetOutline(bold, FontSamples.VariableD, decimals: 3));
            Assert.Equal(600, bold.Face.GetAdvanceWidth(FontSamples.VariableD));
        }
    }

    [Theory]

    // The region starts at 0.25, peaks at 0.5 and ends at 1, on the values the avar table gives: 650 is where it starts,
    // 775 is 0.625, three quarters of the way down from the peak, and 900 is where it ends.
    [InlineData("wght=650", 0)]
    [InlineData("wght=775", 30)]
    [InlineData("wght=900", 0)]
    [InlineData("wght=712.5", 30)]
    [InlineData("wght=100", 0)]
    public void ARegionCanStartAwayFromTheDefault(string variations, int rise)
    {
        var instance = FontTestSupport.WithVariations(Variable, variations);
        var expected = string.Create(CultureInfo.InvariantCulture, $"M0,{rise}L0,{600 + rise}L300,{600 + rise}L600,{600 + rise}L600,{rise}L300,{rise}L0,{rise}Z");
        Assert.Equal(0.0, FontTestSupport.GetOutlineDifference(expected, FontTestSupport.GetOutline(instance, FontSamples.VariableC, decimals: 3))!.Value, 0.002);
    }

    [Fact]
    public void TheComponentsOfACompositeGlyphMoveAndVary()
    {
        foreach (var font in (Font[])[Variable, VariableWithoutMetrics])
        {
            // E: A as the instance draws it, and B as the instance draws it, moved by (600, 0) and by the delta of
            // its offset, (+40, +10).
            var bold = FontTestSupport.WithVariations(font, "wght=900");
            Assert.Equal(
                "M80,0L80,700L560,700L560,0L80,0ZM690,10L690,610L1170,610L1170,10L690,10Z",
                FontTestSupport.GetOutline(bold, FontSamples.VariableE, decimals: 3));
            Assert.Equal(1220, bold.Face.GetAdvanceWidth(FontSamples.VariableE));

            // F: B scaled by one half; the delta of its offset, which names its point alone, is not scaled.
            var wide = FontTestSupport.WithVariations(font, "wdth=200");
            Assert.Equal(
                "M100,0L100,700L900,700L900,0L100,0ZM1125,0L1125,250L1325,250L1325,0L1125,0Z",
                FontTestSupport.GetOutline(wide, FontSamples.VariableF, decimals: 3));
            Assert.Equal(1000, wide.Face.GetAdvanceWidth(FontSamples.VariableF));

            // H: deltas of one and two bytes and runs of zeros.
            Assert.Equal(
                "M0,0L0,700L100,700L100,400L400,400L400,700L700,705L700,0L500,-5L100,0L0,0Z",
                FontTestSupport.GetOutline(wide, FontSamples.VariableH, decimals: 3));
            Assert.Equal(1100, wide.Face.GetAdvanceWidth(FontSamples.VariableH));

            // A glyph without outline varies its advance: its only points are the phantom points.
            Assert.Equal("", FontTestSupport.GetOutline(wide, FontSamples.VariableSpace));
            Assert.Equal(600, wide.Face.GetAdvanceWidth(FontSamples.VariableSpace));
            Assert.Equal(450, FontTestSupport.WithVariations(font, "wdth=150").Face.GetAdvanceWidth(FontSamples.VariableSpace));
            Assert.Equal(300, bold.Face.GetAdvanceWidth(FontSamples.VariableSpace));
        }
    }

    [Fact]
    public void AGlyphIsDrawnFromItsOrigin()
    {
        // G: its outline starts at 100 and its left side bearing is 60: the origin is at 40, and the glyph is drawn 40
        // units to the left of its coordinates, as a TrueType rasterizer places it.
        Assert.Equal("M60,0L60,700L460,700L460,0L60,0Z", FontTestSupport.GetOutline(Variable, FontSamples.VariableG));
        Assert.Equal("M60,0L60,700L460,700L460,0L60,0Z", FontTestSupport.GetOutline(FontTestSupport.WithVariations(Variable, "wght=900"), FontSamples.VariableG));

        // In the font without HVAR table, the origin and the advance point of G move together by 20 units at the
        // heaviest weight: the glyph is drawn 20 units further left, and its advance is the same.
        var bold = FontTestSupport.WithVariations(VariableWithoutMetrics, "wght=900");
        Assert.Equal("M40,0L40,700L440,700L440,0L40,0Z", FontTestSupport.GetOutline(bold, FontSamples.VariableG));
        Assert.Equal(600, bold.Face.GetAdvanceWidth(FontSamples.VariableG));

        // A static font does the same; a composite glyph takes the origin of the component whose metrics it uses.
        var builder = FontSamples.Boxes();
        builder.Glyphs[FontSamples.BoxA].LeftSideBearing = 28;
        var boxes = FontTestSupport.Load(builder);
        Assert.Equal("M28,0L28,768L796,768L796,0L28,0Z", FontTestSupport.GetOutline(boxes, FontSamples.BoxA));
        Assert.Equal("M28,0L28,768L796,768L796,0L28,0ZM412,832L412,960L668,960L668,832L412,832Z", FontTestSupport.GetOutline(boxes, FontSamples.CompositeAacute));
        Assert.Equal("M64,0L64,512L448,512L448,0L64,0Z", FontTestSupport.GetOutline(boxes, FontSamples.BoxB));
    }

    [Fact]
    public void TheMetricsOfAnInstanceVary()
    {
        var regular = Variable.Metrics;
        Assert.Equal((800, 200, 0, 500, 700), (regular.Ascent, regular.Descent, regular.LineGap, regular.XHeight, regular.CapHeight));
        Assert.Equal((100, 50, 250, 50), (regular.UnderlinePosition, regular.UnderlineThickness, regular.StrikethroughPosition, regular.StrikethroughThickness));

        var bold = FontTestSupport.WithVariations(Variable, "wght=900").Metrics;
        Assert.Equal((850, 230, 12, 520, 710), (bold.Ascent, bold.Descent, bold.LineGap, bold.XHeight, bold.CapHeight));
        Assert.Equal((120, 80, 265, 75), (bold.UnderlinePosition, bold.UnderlineThickness, bold.StrikethroughPosition, bold.StrikethroughThickness));

        var light = FontTestSupport.WithVariations(Variable, "wght=100").Metrics;
        Assert.Equal((780, 190, 0, 500, 700), (light.Ascent, light.Descent, light.LineGap, light.XHeight, light.CapHeight));
        Assert.Equal((100, 40, 250, 45), (light.UnderlinePosition, light.UnderlineThickness, light.StrikethroughPosition, light.StrikethroughThickness));

        // The width does not change the metrics of this font; the metrics of an instance are scaled like the others.
        Assert.Equal(regular.Ascent, FontTestSupport.WithVariations(Variable, "wdth=200").Metrics.Ascent);
        Assert.Equal(17, FontTestSupport.WithVariations(Variable, "wght=900").GetMetrics(20).Ascent);
    }

    [Theory]
    [InlineData("wght=400", "M100,0L100,700L500,700L500,0L100,0Z", "M50,0L50,500L450,500L450,0L50,0Z", "M0,0L300,600L600,0L0,0Z", 600, 500)]
    [InlineData("wght=900", "M80,0L80,700L540,700L540,0L80,0Z", "M50,0L50,600L530,600L530,0L50,0Z", "M0,0L300,700L600,0L0,0Z", 640, 580)]
    [InlineData("wght=100", "M130,0L130,700L470,700L470,0L130,0Z", "M50,0L50,500L450,500L450,0L50,0Z", "M0,0L300,600L600,0L0,0Z", 560, 500)]
    [InlineData("wght=650", "M90,0L90,700L520,700L520,0L90,0Z", "M50,0L50,550L490,550L490,0L50,0Z", "M0,0L300,650L600,0L0,0Z", 620, 540)]
    [InlineData("wght=250", "M115,0L115,700L485,700L485,0L115,0Z", "M50,0L50,500L450,500L450,0L50,0Z", "M0,0L300,600L600,0L0,0Z", 580, 500)]
    public void TheCharstringsOfACff2TableBlendTheirArguments(string variations, string a, string b, string c, int advanceOfA, int advanceOfB)
    {
        // A blends with the two regions of the first subtable of the store; B, of the second font DICT, with the only
        // region of the second subtable, in a subroutine; C selects the second subtable itself.
        foreach (var format in (int[])[0, 3, 4])
        {
            var font = FontTestSupport.WithVariations(format == 3 ? VariableCharstrings : FontTestSupport.Load(FontSamples.VariableCharstrings(format)), variations);
            Assert.Equal(a, FontTestSupport.GetOutline(font, 1, decimals: 3));
            Assert.Equal(b, FontTestSupport.GetOutline(font, 2, decimals: 3));
            Assert.Equal(c, FontTestSupport.GetOutline(font, 3, decimals: 3));
            Assert.Equal("", FontTestSupport.GetOutline(font, 5));
            Assert.Equal(advanceOfA, font.Face.GetAdvanceWidth(1));
            Assert.Equal(advanceOfB, font.Face.GetAdvanceWidth(2));
            Assert.Equal("M50,0L50,700L450,700L450,0L50,0Z", FontTestSupport.GetOutline(font, 0));
        }
    }

    [Fact]
    public void ABlendReplacesSeveralValuesAtOnce()
    {
        // D: a curve from (100, 0) whose six arguments are blended by one operator. The arguments are (0, 300),
        // (200, 100) and (200, 0); at the heaviest weight they are (0, 320), (190, 130) and (240, 0), and at the
        // lightest (0, 310), (200, 90) and (180, 0).
        Assert.Equal("M100,0C100,300 300,400 500,400L500,0L100,0Z", FontTestSupport.GetOutline(VariableCharstrings, 4));
        Assert.Equal("M100,0C100,320 290,450 530,450L530,50L100,0Z", FontTestSupport.GetOutline(FontTestSupport.WithVariations(VariableCharstrings, "wght=900"), 4));
        Assert.Equal("M100,0C100,310 300,400 480,400L480,0L100,0Z", FontTestSupport.GetOutline(FontTestSupport.WithVariations(VariableCharstrings, "wght=100"), 4));
        Assert.Equal("M100,0C100,305 297.5,412.5 507.5,412.5L507.5,12.5L100,0Z", FontTestSupport.GetOutline(FontTestSupport.WithVariations(VariableCharstrings, "wght=525"), 4, decimals: 3));
    }

    [Fact]
    public void TheFormsOfTheVariationTablesGiveTheSameInstances()
    {
        // The peaks of the regions in each tuple variation instead of once for the table, and 32-bit offsets.
        var builder = FontSamples.Variable();
        builder.ShareVariationTuples = false;
        builder.UseLongVariationOffsets = true;
        AssertSameInstances(FontTestSupport.Load(builder));

        // The advances without a map from the glyphs to the items of the store: the item of a glyph is its index.
        builder = FontSamples.Variable();
        var store = new FontVariationStore();
        store.Regions.AddRange(builder.AdvanceVariations!.Regions);
        var items = new FontVariationSubtable { Regions = [0, 1, 2, 3, 4] };
        items.Items.AddRange([[0, 0, 0, 0, 0], [0, 0, 300, 0, 0], [40, -40, 400, -200, 50], [80, 0, 0, 0, 0], [0, 0, 200, -100, 0], [0, 0, 0, 0, 0], [120, -40, 400, -200, 50], [40, -40, 400, -200, 50], [0, 0, 0, 0, 0], [0, 0, 300, 0, 0]]);
        store.Subtables.Add(items);
        builder.AdvanceVariations = store;
        builder.AdvanceVariationMap = null;
        AssertSameInstances(FontTestSupport.Load(builder));

        // Deltas of 32 and 16 bits, in a column order that makes every delta wide.
        var wide = new FontVariationSubtable { Regions = [0, 1, 2, 3, 4], UseLongDeltas = true };
        wide.Items.AddRange(items.Items);
        wide.Items[0] = [0, 0, 0, 0, 100000];
        store.Subtables[0] = wide;
        AssertSameInstances(FontTestSupport.Load(builder));
        Assert.Equal(100500, FontTestSupport.WithVariations(FontTestSupport.Load(builder), "wght=900,wdth=200").Face.GetAdvanceWidth(0));

        // A map with a 32-bit count and entries of four bytes; a glyph beyond the map uses its last entry.
        builder = FontSamples.Variable();
        builder.AdvanceVariationMap = FontVariationWriter.WriteIndexMap([(0, 0), (1, 0), (0, 1), (0, 2), (0, 3), (0, 0), (0, 4), (0, 1), (0, 0), (1, 0)], format: 1, entrySize: 4);
        AssertSameInstances(FontTestSupport.Load(builder));
        builder.AdvanceVariationMap = FontVariationWriter.WriteIndexMap([(0, 0), (1, 0), (0, 1)], entrySize: 3);
        var font = FontTestSupport.WithVariations(FontTestSupport.Load(builder), "wght=900");
        Assert.Equal((640, 540, 740, 640), (font.Face.GetAdvanceWidth(FontSamples.VariableA), font.Face.GetAdvanceWidth(FontSamples.VariableB), font.Face.GetAdvanceWidth(FontSamples.VariableC), font.Face.GetAdvanceWidth(FontSamples.VariableD)));

        static void AssertSameInstances(Font font)
        {
            foreach (var variations in (string[])["wght=900", "wght=100,wdth=50", "wght=775,wdth=150", "wdth=200"])
            {
                var expected = FontTestSupport.WithVariations(Variable, variations);
                var actual = FontTestSupport.WithVariations(font, variations);
                for (var glyph = 0; glyph < expected.GlyphCount; glyph++)
                {
                    Assert.Equal(FontTestSupport.GetOutline(expected, glyph, decimals: 6), FontTestSupport.GetOutline(actual, glyph, decimals: 6));
                    if (glyph != 0)
                    {
                        Assert.Equal(expected.Face.GetAdvanceWidth(glyph), actual.Face.GetAdvanceWidth(glyph));
                    }
                }
            }
        }
    }

    [Fact]
    public void DeltasCanBeWiderThanSixteenBits()
    {
        // A delta of 32 bits for the right side of A, which the format of the table allows and the points of an outline
        // do not: the glyph is refused where its points leave the coordinates an outline can have.
        var builder = FontSamples.Variable();
        var a = builder.Glyphs[FontSamples.VariableA];
        a.Variations[2] = new FontTupleVariation { Peak = [0, 1], Deltas = [(0, 0), (0, 0), (100000, 0), (100000, 0), (0, 0), (100000, 0), (0, 0), (0, 0)] };
        builder.AdvanceVariations = null;
        var font = FontTestSupport.Load(builder);
        var wide = FontTestSupport.WithVariations(font, "wdth=200");
        Assert.Equal("M100,0L100,700L100500,700L100500,0L100,0Z", FontTestSupport.GetOutline(wide, FontSamples.VariableA));
        Assert.Equal(100600, wide.Face.GetAdvanceWidth(FontSamples.VariableA));

        a.Variations[2] = new FontTupleVariation { Peak = [0, 1], Deltas = [(0, 0), (0, 0), (100000000, 0), (100000000, 0), (0, 0), (0, 0), (0, 0), (0, 0)] };
        wide = FontTestSupport.WithVariations(FontTestSupport.Load(builder), "wdth=200");
        Assert.Throws<InvalidImageContentException>(() => FontTestSupport.GetOutline(wide, FontSamples.VariableA));
    }

    [Fact]
    public void MalformedVariationTablesAreRejectedOrLeftOut()
    {
        var tables = FontSamples.Variable().BuildTables();
        var heavy = "wght=900";
        var defaultA = "M100,0L100,700L500,700L500,0L100,0Z";

        // A glyph variation table that cannot apply, because it is for another number of axes, has another version, or ends
        // before its shared tuples or its offsets: the outlines cannot vary, and the font has no axis, so that no
        // instance has the advances of outlines that are not drawn.
        foreach (var malformed in (byte[][])[Patch("gvar", table => table[5] = 3), Patch("gvar", table => table[1] = 2), Patch("gvar", table => table[8] = 0x7F), Patch("gvar", table => table[16] = 0x7F), [], tables["gvar"][..8], tables["gvar"][..24]])
        {
            var fixedFont = Load(tables, "gvar", malformed);
            Assert.Empty(fixedFont.VariationAxes);
            Assert.Same(fixedFont, fixedFont.WithVariations(new FontVariationSetting("wght", 900)));
            Assert.Equal(defaultA, FontTestSupport.GetOutline(fixedFont, FontSamples.VariableA));
            Assert.Equal(600, fixedFont.Face.GetAdvanceWidth(FontSamples.VariableA));
        }

        // Without the table, the font is valid: its other tables vary, as those of a font whose color glyphs vary.
        var withoutOutlines = new SortedDictionary<string, byte[]>(tables, StringComparer.Ordinal);
        withoutOutlines.Remove("gvar");
        var font = Font.Load(FontBuilder.WriteSfnt(withoutOutlines));
        Assert.HasCount(2, font.VariationAxes);
        Assert.Equal(640, FontTestSupport.WithVariations(font, heavy).Face.GetAdvanceWidth(FontSamples.VariableA));

        // A tuple variation that refers to a shared tuple the table does not have. The default instance does not read
        // the variations.
        font = Edit("gvar", table => table[7] = 0);
        Assert.Equal(defaultA, FontTestSupport.GetOutline(font, FontSamples.VariableA));
        var exception = Assert.Throws<InvalidImageContentException>(() => FontTestSupport.GetOutline(FontTestSupport.WithVariations(font, heavy), FontSamples.VariableA));
        Assert.Contains("'gvar'", exception.Message, StringComparison.Ordinal);

        // The variations of a glyph outside the table, and a table cut inside the deltas of a glyph.
        font = Load(tables, "gvar", tables["gvar"][..80]);
        Assert.Throws<InvalidImageContentException>(() => FontTestSupport.GetOutline(FontTestSupport.WithVariations(font, heavy), FontSamples.VariableH));
        Assert.Throws<InvalidImageContentException>(() => TextLayout.Create("H", FontTestSupport.WithVariations(font, "wdth=200"), 20));

        // An advance variation table whose store is not where it says is left out: the advances then vary with the
        // phantom points of the glyphs, as in a font without this table.
        font = Edit("HVAR", table => table[6] = 0x7F);
        Assert.Equal(640, FontTestSupport.WithVariations(font, heavy).Face.GetAdvanceWidth(FontSamples.VariableA));
        Assert.Equal(841, FontTestSupport.WithVariations(font, "wght=775,wdth=150").Face.GetAdvanceWidth(FontSamples.VariableF));
        Assert.Equal("M80,0L80,700L560,700L560,0L80,0Z", FontTestSupport.GetOutline(FontTestSupport.WithVariations(font, heavy), FontSamples.VariableA));

        // A metrics variation table of another version is not read.
        font = Edit("MVAR", table => table[1] = 2);
        Assert.Equal(800, FontTestSupport.WithVariations(font, heavy).Metrics.Ascent);

        // An axis table of another version, or without axis: the font does not vary.
        font = Edit("fvar", table => table[1] = 2);
        Assert.Empty(font.VariationAxes);
        Assert.Same(font, font.WithVariations(new FontVariationSetting("wght", 900)));
        font = Edit("fvar", table => table[9] = 0);
        Assert.Empty(font.VariationAxes);

        // Axis records shorter than their fields, instance records shorter than their coordinates, an axis whose tag is
        // not text, and a table cut inside its instances: the font does not vary either.
        foreach (var malformed in (byte[][])[Patch("fvar", table => table[11] = 16), Patch("fvar", table => table[15] = 8), Patch("fvar", table => table[16] = 0x07), tables["fvar"][..^6], tables["fvar"][..24]])
        {
            font = Load(tables, "fvar", malformed);
            Assert.Empty(font.VariationAxes);
            Assert.Equal(defaultA, FontTestSupport.GetOutline(font, FontSamples.VariableA));
        }

        // An axis whose default is outside its range: the range is widened to it.
        font = Edit("fvar", table => (table[20], table[21]) = (0x01, 0xF4));
        Assert.Equal((400, 400, 900), (font.VariationAxes[0].Minimum, font.VariationAxes[0].Default, font.VariationAxes[0].Maximum));

        // The work of the tuple variations is charged to the complexity of the glyph: A has four points, five tuple
        // variations of two axes, and eight points with its phantom points.
        var limited = new FontLoadOptions { Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxGlyphComplexity = 20 } } };
        font = Font.Load(FontBuilder.WriteSfnt(tables), limited);
        Assert.Equal(defaultA, FontTestSupport.GetOutline(font, FontSamples.VariableA));
        var limit = Assert.Throws<ImageResourceLimitException>(() => FontTestSupport.GetOutline(FontTestSupport.WithVariations(font, heavy), FontSamples.VariableA));
        Assert.Equal(ImageResourceLimitKind.GlyphComplexity, limit.Kind);

        Font Edit(string tag, Action<byte[]> edit) => Load(tables, tag, Patch(tag, edit));

        byte[] Patch(string tag, Action<byte[]> edit)
        {
            var table = (byte[])tables[tag].Clone();
            edit(table);
            return table;
        }

        static Font Load(SortedDictionary<string, byte[]> tables, string tag, byte[] table)
        {
            var copy = new SortedDictionary<string, byte[]>(tables, StringComparer.Ordinal) { [tag] = table };
            return Font.Load(FontBuilder.WriteSfnt(copy));
        }
    }

    [Fact]
    public void AnAdvanceVariationTableThatIsTruncatedIsLeftOut()
    {
        // The advances of the table are not those of the outlines, to tell which ones an instance has
        var builder = FontSamples.Variable();
        builder.AdvanceVariations = CreateStore(regionCount: 1, delta: 1000, itemCount: builder.Glyphs.Count);
        builder.AdvanceVariationMap = FontVariationWriter.WriteIndexMap([.. Enumerable.Range(0, builder.Glyphs.Count).Select(glyph => (0, glyph))]);
        var tables = builder.BuildTables();
        var hvar = tables["HVAR"];
        for (var length = 0; length <= hvar.Length; length++)
        {
            tables["HVAR"] = hvar[..length];
            var face = Font.Load(FontBuilder.WriteSfnt(tables)).Face.WithCoordinates([900 << 16, 100 << 16]);
            var isValid = length == hvar.Length;
            Assert.Equal(!isValid, face.VariesAdvancesWithOutlines);
            Assert.Equal(isValid ? 1600 : 640, face.GetAdvanceWidth(FontSamples.VariableA));
        }
    }

    [Fact]
    public void AVariationStoreIsValidWhenEveryItemIsInsideTheTable()
    {
        // The deltas of the glyphs, in rows of narrow, wide and long numbers
        foreach (var (delta, isLong) in new[] { (5, false), (500, false), (500, true), (50_000, true) })
        {
            var store = FontVariationWriter.WriteStore(CreateStore(regionCount: 3, delta, itemCount: 4, isLong), axisCount: 2);
            Assert.True(ItemVariationStore.IsValid(store, 0));
            for (var length = 0; length < store.Length; length++)
            {
                Assert.False(ItemVariationStore.IsValid(store.AsSpan(0, length), 0));
            }

            int[] coordinates = [1 << 14, 0];
            Assert.Equal(3 * delta, ItemVariationDeltas.Create(store, 0, coordinates).GetDelta(store, 0, 3));

            // An item, a subtable, and a subtable without offset: they have no delta
            Assert.Equal(0, ItemVariationDeltas.Create(store, 0, coordinates).GetDelta(store, 0, 4));
            Assert.Equal(0, ItemVariationDeltas.Create(store, 0, coordinates).GetDelta(store, 1, 0));
            store.AsSpan(8, 4).Clear();
            Assert.True(ItemVariationStore.IsValid(store, 0));
            Assert.Equal(0, ItemVariationDeltas.Create(store, 0, coordinates).GetDelta(store, 0, 0));
        }

        foreach (var format in new[] { 0, 1 })
        {
            var map = FontVariationWriter.WriteIndexMap([(0, 0), (1, 5), (0, 300)], format);
            Assert.True(ItemVariationStore.IsValidIndexMap(map, 0));
            for (var length = 0; length < map.Length; length++)
            {
                Assert.False(ItemVariationStore.IsValidIndexMap(map.AsSpan(0, length), 0));
            }
        }
    }

    [Fact]
    public void AnItemOfManyRegionsIsReadOnceForAnInstance()
    {
        // Every glyph has the same advance delta, and every value of the layout tables can refer to the same item: the
        // sum over the regions is done once for the instance, whatever the number of values that are read.
        const int RegionCount = 3000;
        var builder = FontSamples.Variable();
        builder.AdvanceVariations = CreateStore(RegionCount, delta: 1, itemCount: 2);
        builder.AdvanceVariationMap = FontVariationWriter.WriteIndexMap([.. builder.Glyphs.Select((_, glyph) => (0, glyph % 2))]);
        builder.RawTables["GDEF"] = CreateGdef(FontVariationWriter.WriteStore(CreateStore(RegionCount, delta: 1, itemCount: 2), axisCount: 2));
        var root = FontTestSupport.Load(builder).Face;
        var face = root.WithCoordinates([900 << 16, 100 << 16]);
        for (var i = 0; i < 1000; i++)
        {
            var glyph = i % face.GlyphCount;
            Assert.Equal(root.GetAdvanceWidth(glyph) + RegionCount, face.GetAdvanceWidth(glyph));

            // This one does not use the advances the instance keeps
            var budget = new GlyphBudget(face.Data.Limits);
            Assert.Equal(root.GetAdvanceWidth(glyph) + RegionCount, face.GetAdvanceWidth(glyph, ref budget));
            Assert.Equal(RegionCount, face.GetLayoutDelta(0, i % 2));
            Assert.Equal(0, face.GetLayoutDelta(0, 2 + i));
            Assert.Equal(0, face.GetLayoutDelta(1 + i, 0));
        }

        foreach (var deltas in new[] { face.Instance!.AdvanceDeltas, face.Instance.LayoutDeltas })
        {
            Assert.NotNull(deltas);
            Assert.Equal(2, deltas.KeptCount);
            Assert.Equal(2 * RegionCount, deltas.KeptRegionsRead);
        }

        // Another instance has its own deltas: the regions have a scalar of 0.625 in it
        Assert.Equal(root.GetAdvanceWidth(FontSamples.VariableA) + (RegionCount * 5 / 8), root.WithCoordinates([775 << 16, 100 << 16]).GetAdvanceWidth(FontSamples.VariableA));
    }

    [Theory]
    [InlineData("fonts/noto-sans-variable/NotoSans-Variable.subset.ttf")]
    [InlineData("font-suites/truetype-hinting/Roboto-Variable.ttf")]
    [InlineData("fonts/noto-sans-cjk-variable/NotoSansCJKjp-Variable.subset.otf")]
    public void TheDeltasOfAnOrdinaryFontAreNotKept(string path)
    {
        var root = Font.Load(FixtureRoot.GetDirectory() / path).Face;
        var face = root.WithCoordinates([.. root.Axes.ToArray().Select(axis => axis.Maximum)]);
        for (var glyph = 0; glyph < face.GlyphCount; glyph++)
        {
            face.GetAdvanceWidth(glyph);
            face.GetAdvanceHeight(glyph);
        }

        foreach (var deltas in new[] { face.Instance!.AdvanceDeltas, face.Instance.VerticalDeltas, face.Instance.BaselineDeltas, face.Instance.LayoutDeltas })
        {
            Assert.Equal(0, deltas?.KeptCount ?? 0);
        }
    }

    [Fact]
    public void TheLargeSubtablesOfAVariationStoreCannotOverlap()
    {
        // The offsets of the subtables follow each other by two bytes, so that every one of them has as many items as the
        // table can hold: their deltas, all together, are far larger than the table.
        const int RegionCount = 100;
        const int SubtableCount = 200;
        var store = new byte[8 + (SubtableCount * 4) + 4 + 20_000];
        store[1] = 1;
        BinaryPrimitives.WriteUInt32BigEndian(store.AsSpan(2), 8 + (SubtableCount * 4));
        BinaryPrimitives.WriteUInt16BigEndian(store.AsSpan(6), SubtableCount);
        for (var i = 0; i < SubtableCount; i++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(store.AsSpan(8 + (i * 4)), (uint)(8 + (SubtableCount * 4) + 4 + (i * 6)));
            BinaryPrimitives.WriteUInt16BigEndian(store.AsSpan(8 + (SubtableCount * 4) + 4 + (i * 6)), 150);
            BinaryPrimitives.WriteUInt16BigEndian(store.AsSpan(8 + (SubtableCount * 4) + 4 + (i * 6) + 4), RegionCount);
        }

        // The regions: 0 axis, 1 region
        BinaryPrimitives.WriteUInt16BigEndian(store.AsSpan(8 + (SubtableCount * 4) + 2), 1);
        Assert.True(ItemVariationStore.IsValid(store, 0));
        Assert.True(ItemVariationDeltas.HasLargeItems(store, 0, out var isOverlapping));
        Assert.True(isOverlapping);
        Assert.Throws<InvalidFontException>(() => ItemVariationDeltas.Create(store, 0, [1 << 14]));

        // The advances are then those of the outlines, and the layout tables have no instance
        var builder = FontSamples.Variable();
        var tables = builder.BuildTables();
        tables["HVAR"] = [0, 1, 0, 0, 0, 0, 0, 20, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, .. store];
        Assert.Equal(640, Font.Load(FontBuilder.WriteSfnt(tables)).Face.WithCoordinates([900 << 16, 100 << 16]).GetAdvanceWidth(FontSamples.VariableA));
        tables["GDEF"] = CreateGdef(store);
        var root = Font.Load(FontBuilder.WriteSfnt(tables)).Face;
        Assert.Throws<InvalidFontException>(() => root.WithCoordinates([900 << 16, 100 << 16]));

        // Several offsets can give the same subtable: its items are read once
        for (var i = 0; i < SubtableCount; i++)
        {
            store.AsSpan(8, 4).CopyTo(store.AsSpan(8 + (i * 4)));
        }

        var deltas = ItemVariationDeltas.Create(store, 0, [1 << 14]);
        for (var i = 0; i < SubtableCount; i++)
        {
            deltas.GetDelta(store, i, 0);
        }

        Assert.Equal(1, deltas.KeptCount);
        Assert.Equal(RegionCount, deltas.KeptRegionsRead);
    }

    [Fact]
    public void AMetricHasOneRecordInTheMetricsVariationTable()
    {
        // A record per metric, sorted by tag: the first one counts, and the tags the table does not define are passed over
        var records = new List<byte>();
        foreach (var (tag, item) in ((string, byte)[])[("aaaa", 1), ("hasc", 0), ("hasc", 1), ("hasc", 1), ("hdsc", 1), ("zzzz", 0)])
        {
            records.AddRange([.. Encoding.ASCII.GetBytes(tag), 0, 0, 0, item]);
        }

        var store = CreateStore(regionCount: 1, delta: 0, itemCount: 0);
        store.Subtables[0].Items.AddRange([[7], [-20]]);
        var tables = FontSamples.Variable().BuildTables();
        tables["MVAR"] = [0, 1, 0, 0, 0, 0, 0, 8, 0, 6, 0, 60, .. records, .. FontVariationWriter.WriteStore(store, axisCount: 2)];
        var face = Font.Load(FontBuilder.WriteSfnt(tables)).Face.WithCoordinates([900 << 16, 100 << 16]);
        Assert.Equal((807, 807, -220, -220), (face.HorizontalAscender, face.TypoAscender, face.HorizontalDescender, face.TypoDescender));
        Assert.HasCount(2, face.Instance!.MetricDeltas);
    }

    [Fact]
    public void TheSumOfTheDeltasOfAMetricDoesNotOverflow()
    {
        // 300 regions of 32-bit deltas: their sum is not a 32-bit number
        var builder = FontSamples.Variable();
        builder.AdvanceVariations = CreateStore(regionCount: 300, delta: int.MinValue, itemCount: 1, isLong: true);
        builder.AdvanceVariationMap = FontVariationWriter.WriteIndexMap([(0, 0)]);
        builder.MetricVariations = CreateStore(regionCount: 300, delta: int.MinValue, itemCount: 1, isLong: true);
        builder.MetricVariationItems.Clear();
        builder.MetricVariationItems["hasc"] = (0, 0);
        builder.MetricVariationItems["hdsc"] = (0, 0);
        var face = FontTestSupport.Load(builder).Face.WithCoordinates([900 << 16, 100 << 16]);
        Assert.Equal(600 - FontErrors.MaxCoordinate, face.GetAdvanceWidth(FontSamples.VariableA));
        Assert.Equal(800 - FontErrors.MaxCoordinate, face.HorizontalAscender);
        Assert.Equal((2 * FontErrors.MaxCoordinate) - 600, face.GetAdvanceHeight(FontSamples.VariableA));
    }

    [Fact]
    public void AnInstanceKeepsTheAdvancesItComputes()
    {
        foreach (var hasTable in new[] { false, true })
        {
            var builder = CreateVerticalFont();
            if (!hasTable)
            {
                builder.AdvanceVariations = null;
            }

            var face = FontTestSupport.Load(builder).Face.WithCoordinates([900 << 16, 100 << 16]);
            Assert.Equal(!hasTable, face.VariesAdvancesWithOutlines);
            var widths = new int[face.GlyphCount];
            var heights = new int[face.GlyphCount];
            Parallel.For(0, 8 * face.GlyphCount, i =>
            {
                var glyph = i % face.GlyphCount;
                Volatile.Write(ref widths[glyph], face.GetAdvanceWidth(glyph));
                Volatile.Write(ref heights[glyph], face.GetAdvanceHeight(glyph));
            });

            for (var glyph = 0; glyph < face.GlyphCount; glyph++)
            {
                var budget = new GlyphBudget(face.Data.Limits);
                Assert.Equal(face.GetAdvanceWidth(glyph, ref budget), widths[glyph]);
            }

            // The tables are not read again: they can be cleared
            foreach (var tag in new[] { FontTags.Gvar, FontTags.Hvar, FontTags.Glyf })
            {
                if (face.TryFindTable(tag, out var offset, out var length))
                {
                    face.Data.RawBytes.AsSpan(offset, length).Clear();
                }
            }

            for (var glyph = 0; glyph < face.GlyphCount; glyph++)
            {
                Assert.Equal(widths[glyph], face.GetAdvanceWidth(glyph));
                Assert.Equal(heights[glyph], face.GetAdvanceHeight(glyph));
            }
        }
    }

    [Theory]
    [InlineData("wght=400", false, "1001,41 1002,742 1003,543 1004,644 1005,645 1006,746 1007,742 1008,748 1009,749")]
    [InlineData("wght=900", false, "1071,51 1202,842 1056,576 1004,644 1005,645 1026,753 1202,842 1008,748 1009,749")]
    [InlineData("wght=775", false, "1045,47 1127,805 1036,564 1004,644 1005,645 1019,750 1127,805 1008,748 1009,749")]
    [InlineData("wght=900", true, "1012,51 1024,842 1036,576 1048,644 1060,645 1072,753 1084,842 1096,748 1108,749")]
    [InlineData("wght=775", true, "1008,47 1016,805 1024,564 1032,644 1039,645 1047,750 1055,805 1063,748 1071,749")]
    public void TheVerticalMetricsOfAnInstanceVaryWithTheOutlines(string variations, bool hasTable, string expected)
    {
        // The advances and the vertical origins of the glyphs, from the space to H, as hb-shape --direction=ttb gives them.
        // The composite glyph F uses the metrics of A.
        var builder = CreateVerticalFont();
        if (hasTable)
        {
            // VVAR gives the advances, and gvar the origins: the table has no mapping for them
            var store = CreateStore(regionCount: 1, delta: 0, itemCount: 0);
            store.Subtables[0].Items.AddRange(builder.Glyphs.Select((_, glyph) => new[] { glyph * 11 }));
            var hvar = FontVariationWriter.WriteHvar(store, axisCount: 2, advanceMap: null);
            hvar[7] += 4;
            builder.RawTables["VVAR"] = [.. hvar[..20], 0, 0, 0, 0, .. hvar[20..]];
        }

        var face = FontTestSupport.WithVariations(FontTestSupport.Load(builder), variations).Face;
        var actual = new List<string>();
        for (var glyph = 1; glyph <= FontSamples.VariableH; glyph++)
        {
            face.GetVerticalOrigin(glyph, scratch: null, out var x, out var y);
            Assert.Equal(face.GetAdvanceWidth(glyph) / 2, x);
            actual.Add(string.Create(CultureInfo.InvariantCulture, $"{face.GetAdvanceHeight(glyph)},{y}"));
        }

        Assert.Equal(expected, string.Join(' ', actual));
    }

    /// <summary>Creates the variable font of the samples with vertical metrics, which vary with the phantom points of its glyphs.</summary>
    private static FontBuilder CreateVerticalFont()
    {
        var builder = FontSamples.Variable();
        AddVariation(FontSamples.VariableA, pointCount: 4, top: 100, bottom: -100);
        AddVariation(FontSamples.VariableB, pointCount: 4, top: 33, bottom: -20);
        AddVariation(1, pointCount: 0, top: 10, bottom: -60);
        AddVariation(FontSamples.VariableE, pointCount: 2, top: 7, bottom: -13);
        AddVariation(FontSamples.VariableF, pointCount: 2, top: 500, bottom: -500);

        var vhea = new byte[36];
        vhea[1] = 1;
        BinaryPrimitives.WriteInt16BigEndian(vhea.AsSpan(4), 500);
        BinaryPrimitives.WriteInt16BigEndian(vhea.AsSpan(6), -500);
        BinaryPrimitives.WriteUInt16BigEndian(vhea.AsSpan(34), (ushort)builder.Glyphs.Count);
        var vmtx = new byte[builder.Glyphs.Count * 4];
        for (var i = 0; i < builder.Glyphs.Count; i++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(vmtx.AsSpan(i * 4), (ushort)(1000 + i));
            BinaryPrimitives.WriteInt16BigEndian(vmtx.AsSpan((i * 4) + 2), (short)(40 + i));
        }

        builder.RawTables["vhea"] = vhea;
        builder.RawTables["vmtx"] = vmtx;
        return builder;

        void AddVariation(int glyph, int pointCount, int top, int bottom)
            => builder.Glyphs[glyph].Variations.Add(new FontTupleVariation { Peak = [1, 0], Points = [pointCount + 2, pointCount + 3], Deltas = [(0, top), (0, bottom)] });
    }

    /// <summary>Creates a variation store for two axes: a subtable whose items have the same delta for every region, each at its peak at the end of the first axis.</summary>
    private static FontVariationStore CreateStore(int regionCount, int delta, int itemCount, bool isLong = false)
    {
        var store = new FontVariationStore();
        for (var i = 0; i < regionCount; i++)
        {
            store.Regions.Add(new FontVariationRegion((0, 1, 1), (0, 0, 0)));
        }

        var subtable = new FontVariationSubtable { Regions = [.. Enumerable.Range(0, regionCount)], UseLongDeltas = isLong };
        for (var i = 0; i < itemCount; i++)
        {
            subtable.Items.Add([.. Enumerable.Repeat(delta, regionCount)]);
        }

        store.Subtables.Add(subtable);
        return store;
    }

    /// <summary>Creates a glyph definition table of version 1.3 that only has a variation store.</summary>
    private static byte[] CreateGdef(byte[] store) => [0, 1, 0, 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 18, .. store];

    [Fact]
    public void MalformedCff2TablesAreRejected()
    {
        // A blend that takes more values than the stack holds, and a blend of a number that is not a count.
        Assert.Throws<InvalidImageContentException>(() => Decode(new FontCharstring().Numbers(1, 2, 5).Op(FontCharstring.Blend).Op(FontCharstring.RMoveTo)));
        Assert.Throws<InvalidImageContentException>(() => Decode(new FontCharstring().Numbers(1, 2, -1).Op(FontCharstring.Blend).Op(FontCharstring.RMoveTo)));
        Assert.Throws<InvalidImageContentException>(() => Decode(new FontCharstring().Op(FontCharstring.Blend)));
        Assert.Throws<InvalidImageContentException>(() => Decode(new FontCharstring().Op(FontCharstring.VsIndex)));

        // A subtable of the store that does not exist has no region: a blend only removes its count.
        Assert.Equal("M10,20L40,60L10,20Z", Decode(new FontCharstring().Op(FontCharstring.VsIndex, 7).Numbers(10, 20, 2).Op(FontCharstring.Blend).Op(FontCharstring.RMoveTo).Op(FontCharstring.RLineTo, 30, 40)));

        // The operators of a CFF2 table are not those of a CFF table.
        var charstrings = new FontCffWriter();
        charstrings.CharStrings.Add(new FontCharstring().Numbers(1, 2, 0).Op(FontCharstring.Blend).Op(FontCharstring.RMoveTo).Op(FontCharstring.EndChar).ToArray());
        var builder = new FontBuilder();
        builder.AddGlyph(FontGlyph.Empty(500));
        charstrings.Apply(builder);
        Assert.Throws<InvalidImageContentException>(() => FontTestSupport.GetOutline(FontTestSupport.Load(builder), 0));

        // A table without font DICT, and a version that is not known.
        var tables = FontSamples.VariableCharstrings().BuildTables();
        var table = (byte[])tables["CFF2"].Clone();
        table[0] = 3;
        Assert.Throws<InvalidImageContentException>(() => Font.Load(FontBuilder.WriteSfnt(new SortedDictionary<string, byte[]>(tables, StringComparer.Ordinal) { ["CFF2"] = table }, 0x4F54544F)));
        Assert.Throws<InvalidImageContentException>(() => Font.Load(FontBuilder.WriteSfnt(new SortedDictionary<string, byte[]>(tables, StringComparer.Ordinal) { ["CFF2"] = tables["CFF2"][..40] }, 0x4F54544F)));

        static string Decode(FontCharstring charstring)
        {
            var builder = new FontBuilder { UnitsPerEm = 1000 };
            builder.Axes.Add(new FontAxisDefinition("wght", 100, 400, 900, "Weight"));
            var store = new FontVariationStore();
            store.Regions.Add(new FontVariationRegion((0, 1, 1)));
            store.Subtables.Add(new FontVariationSubtable { Regions = [0] });
            var cff2 = new FontCff2Writer { VariationStore = store };
            builder.AddGlyph(FontGlyph.Empty(500));
            cff2.CharStrings.Add(charstring.ToArray());
            cff2.Apply(builder);
            return FontTestSupport.GetOutline(FontTestSupport.WithVariations(FontTestSupport.Load(builder), "wght=900"), 0);
        }
    }

    [Fact]
    public void ATextIsLaidOutAndDrawnWithAnInstance()
    {
        // "AB" at 20 pixels: A advances by 600 units and B by 500; at the heaviest weight, by 640 and 580.
        var regular = TextLayout.Create("AB", Variable, 20);
        var bold = TextLayout.Create("AB", FontTestSupport.WithVariations(Variable, "wght=900"), 20);
        Assert.Equal(22, regular.Width);
        Assert.Equal(24.4, bold.Width, 1e-9);

        // The line is as tall as the ascent and the descent of the instance: 800 and 200 units, then 850 and 230 with
        // a line gap of 12.
        Assert.Equal(20, regular.Height);
        Assert.Equal(21.84, bold.Height, 1e-9);

        // The ink: A from 100 to 500 and B from 650 to 1050 units, 700 units tall; then A from 80 to 560 and B from 690
        // to 1170, where B is 600 units tall.
        Assert.Equal(RectangleD.FromLTRB(2, 2, 21, 16), regular.InkBounds);
        var ink = bold.InkBounds;
        Assert.Equal(1.6, ink.Left, 1e-9);
        Assert.Equal(23.4, ink.Right, 1e-9);

        // Two instances of a font in one text are two fonts.
        var rich = new RichTextBuilder()
            .Append("A", new TextStyle(Variable, 20))
            .Append("A", new TextStyle(FontTestSupport.WithVariations(Variable, "wdth=200"), 20))
            .Build();
        Assert.Equal(32, TextLayout.Create(rich).Width);

        using var image = new Image<Gray8>(40, 30, new Gray8(0));
        image.Draw(bold, static (canvas, layout) => canvas.FillText(new Rgba32(255, 255, 255), layout, new PointD(0.4, 0)));

        // A is drawn from x = 0.4 + 1.6 = 2 to 0.4 + 11.2 = 11.6: the pixel 2 is covered, the pixel 11 by six tenths.
        var baseline = (int)Math.Floor(bold.Baseline);
        Assert.Equal(new Gray8(255), image.Frames[0][2, baseline - 2]);
        Assert.Equal(new Gray8(153), image.Frames[0][11, baseline - 2]);
        Assert.Equal(new Gray8(0), image.Frames[0][1, baseline - 2]);
    }

    [Fact]
    public void TheControlValuesOfAnInstanceVary()
    {
        // One axis and four control values. The first tuple variation is at the end of the axis, with the private
        // points 1 and 3 and the deltas 10 and -20; the second one adds 4 to every value in a region from 0 to 1 that
        // peaks at 0.5. At 0.5: half of the first one and all of the second one; at 0.25, a quarter and a half.
        byte[] privatePoints = [0, 1, 0, 0, 0, 2, 0, 24, 0, 7, 0xA0, 0, 0x40, 0, 0, 5, 0xC0, 0, 0x20, 0, 0, 0, 0x40, 0, 2, 1, 1, 2, 1, 10, 0xEC, 3, 4, 4, 4, 4];
        Assert.Equal([4.0, 9, 4, -6], GetControlValueDeltas(privatePoints, 0x2000));
        Assert.Equal([0.0, 10, 0, -20], GetControlValueDeltas(privatePoints, 0x4000));
        Assert.Equal([2.0, 4.5, 2, -3], GetControlValueDeltas(privatePoints, 0x1000));
        Assert.Equal([0.0, 0, 0, 0], GetControlValueDeltas(privatePoints, 0));
        Assert.Equal([0.0, 0, 0, 0], GetControlValueDeltas(privatePoints, -0x4000));

        // The second variation with the points the table shares: 0 and 2.
        byte[] sharedPoints = [0, 1, 0, 0, 0x80, 2, 0, 24, 0, 7, 0xA0, 0, 0x40, 0, 0, 3, 0xC0, 0, 0x20, 0, 0, 0, 0x40, 0, 2, 1, 0, 2, 2, 1, 1, 2, 1, 10, 0xEC, 1, 4, 4];
        Assert.Equal([4.0, 5, 4, -10], GetControlValueDeltas(sharedPoints, 0x2000));

        // The table has no shared tuples: a variation must give its peak. A table of another version is ignored.
        var withoutPeak = (byte[])privatePoints.Clone();
        withoutPeak[10] = 0x20;
        Assert.Throws<InvalidFontException>(() => GetControlValueDeltas(withoutPeak, 0x2000));
        var otherVersion = (byte[])privatePoints.Clone();
        otherVersion[1] = 2;
        Assert.Equal([0.0, 0, 0, 0], GetControlValueDeltas(otherVersion, 0x2000));

        static double[] GetControlValueDeltas(byte[] table, int coordinate)
        {
            var sums = new double[4];
            var budget = new GlyphBudget(FontResourceLimits.Default);
            CvarTable.AddDeltas(table, 1, [coordinate], sums, ref budget);
            return sums;
        }
    }

    [Fact]
    public void ThePointNumbersThatTupleVariationsShareAreCounted()
    {
        // 1,000 point numbers in runs of 1, that no tuple variation uses: they are read to find what follows them
        const int Runs = 1000;
        byte[] points = [0x80 | (Runs >> 8), Runs & 0xFF, .. new byte[Runs * 2]];

        // A glyph of a table of one axis, without shared tuples, and with 32-bit offsets
        byte[] glyph = [0x80, 0, 0, 4, .. points];
        var gvar = new byte[28 + glyph.Length];
        gvar[1] = 1;
        gvar[5] = 1;
        gvar[11] = 28;
        gvar[13] = 1;
        gvar[15] = 1;
        gvar[19] = 28;
        BinaryPrimitives.WriteInt32BigEndian(gvar.AsSpan(24), glyph.Length);
        glyph.CopyTo(gvar.AsSpan(28));
        var budget = new GlyphBudget(FontResourceLimits.Default);
        var variations = GvarTable.Read(gvar, axisCount: 1);
        Assert.NotNull(variations);
        variations.AddDeltas(gvar, 0, [0x4000], 4, 0, new double[4], new double[4], contours: default, work: default, ref budget);
        Assert.Equal(Runs, budget.Used);

        byte[] cvar = [0, 1, 0, 0, 0x80, 0, 0, 8, .. points];
        budget = new GlyphBudget(FontResourceLimits.Default);
        CvarTable.AddDeltas(cvar, 1, [0x4000], new double[4], ref budget);
        Assert.Equal(Runs, budget.Used);

        Assert.Throws<FontResourceLimitException>(() =>
        {
            var small = new GlyphBudget(new FontResourceLimits { MaxGlyphComplexity = Runs - 1 });
            variations.AddDeltas(gvar, 0, [0x4000], 4, 0, new double[4], new double[4], contours: default, work: default, ref small);
        });
    }

    [Fact]
    public void AnInstanceIsHintedWithItsInstructions()
    {
        // The variable font of the hinting suite: the instance is hinted with the TrueType instructions, from its own
        // points and control values, which the default instance does not have.
        var root = FixtureRoot.GetDirectory() / "font-suites" / "truetype-hinting";
        var environment = new PooledFontEnvironment(FontResourceLimits.Default, 16 * 1024 * 1024);
        var face = FontLoader.Load(File.ReadAllBytes(root / "DroidSans-Variable.ttf"), environment)[0];
        var bold = face.WithCoordinates([900 << 16, 100 << 16]);
        using var scratch = new GlyphScratch(environment.CreateAllocator("test"));
        using var regular = GlyphHinter.Create(face, 20, GlyphHinting.Full, scratch, environment.CreateAllocator("hinter"));
        using var hinted = GlyphHinter.Create(bold, 20, GlyphHinting.Full, scratch, environment.CreateAllocator("hinter"));
        Assert.Equal(GlyphHinting.Full, hinted.Hinting);
        var glyph = face.MapCodePoint('m');
        var budget = new GlyphBudget(FontResourceLimits.Default);
        var regularAdvance = regular.DecodeOutline(glyph, new NullOutlineSink(), scratch, ref budget);
        budget = new GlyphBudget(FontResourceLimits.Default);
        var boldAdvance = hinted.DecodeOutline(glyph, new NullOutlineSink(), scratch, ref budget);
        Assert.Equal(Math.Floor(boldAdvance), boldAdvance);
        Assert.True(boldAdvance > regularAdvance, $"{boldAdvance} > {regularAdvance}");
    }

    [Fact]
    public void OnlyTheAscenderAndTheDescenderOfMvarVaryTheVerticalPhantomPoints()
    {
        // A font without vertical metrics: the vertical phantom points of the hinter are its ascender and its
        // descender, which MVAR moves with its records hasc and hdsc; its other records (the underline, ...) do not.
        var face = Variable.Face;
        Assert.False(face.HasVerticalMetrics);
        Assert.True(face.WithCoordinates([900 << 16, 100 << 16]).VariesVerticalMetrics);
        Assert.False(face.VariesVerticalMetrics);

        var builder = FontSamples.Variable();
        builder.MetricVariationItems.Remove("hasc");
        builder.MetricVariationItems.Remove("hdsc");
        var underlineOnly = FontTestSupport.Load(builder).Face;
        var heavy = underlineOnly.WithCoordinates([900 << 16, 100 << 16]);
        Assert.NotEqual(underlineOnly.UnderlinePosition, heavy.UnderlinePosition);
        Assert.False(heavy.VariesVerticalMetrics);
    }

    private sealed class NullOutlineSink : OutlineSink
    {
        public override void MoveTo(double x, double y)
        {
        }

        public override void LineTo(double x, double y)
        {
        }

        public override void QuadraticTo(double controlX, double controlY, double x, double y)
        {
        }

        public override void CubicTo(double control1X, double control1Y, double control2X, double control2Y, double x, double y)
        {
        }

        public override void Close()
        {
        }
    }
}
