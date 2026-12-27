using System.Buffers.Binary;
using System.Text;
using Meziantou.Framework.Imaging.CorpusGenerator.Common;
using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.Imaging.TestHarness.Fixtures;
using Meziantou.Framework.Imaging.Typography;

namespace Meziantou.Framework.Imaging.Tests;

/// <summary>Font loading and font tables, on fonts built by the test (Common/FontBuilder.cs) whose content is known by construction.</summary>
public sealed class FontTests
{
    [Fact]
    public void AFontExposesItsNamesAndItsStyle()
    {
        var font = FontTestSupport.Load(FontSamples.Boxes());

        Assert.Equal("Meziantou Boxes", font.FamilyName);
        Assert.Equal("Regular", font.SubfamilyName);
        Assert.Equal("MeziantouBoxes-Regular", font.PostScriptName);
        Assert.Equal(400, font.Weight);
        Assert.False(font.IsItalic);
        Assert.False(font.IsMonospaced);
        Assert.Equal(1024, font.UnitsPerEm);
        Assert.Equal(13, font.GlyphCount);

        var styled = FontSamples.Boxes();
        styled.WeightClass = 700;
        styled.IsBold = true;
        styled.IsItalic = true;
        styled.IsMonospaced = true;
        styled.PostScriptName = null;
        var bold = FontTestSupport.Load(styled);
        Assert.Equal(700, bold.Weight);
        Assert.True(bold.IsItalic);
        Assert.True(bold.IsMonospaced);
        Assert.Null(bold.PostScriptName);
    }

    [Fact]
    public void TheTypographicNamesReplaceTheLegacyNames()
    {
        var builder = FontSamples.Boxes();
        builder.FamilyName = "Meziantou Boxes Light";
        builder.SubfamilyName = "Regular";
        builder.TypographicFamilyName = "Meziantou Boxes";
        builder.TypographicSubfamilyName = "Light";

        var font = FontTestSupport.Load(builder);

        Assert.Equal("Meziantou Boxes", font.FamilyName);
        Assert.Equal("Light", font.SubfamilyName);
    }

    [Fact]
    public void TheNamesAreReadFromTheMacintoshPlatformWhenItIsTheOnlyOne()
    {
        var builder = FontSamples.Boxes();
        builder.OmitWindowsNames = true;
        Assert.Equal("Meziantou Boxes", FontTestSupport.Load(builder).FamilyName);

        // With both platforms, the Windows names win; here they are the same.
        builder.OmitWindowsNames = false;
        builder.WriteMacintoshNames = true;
        Assert.Equal("Meziantou Boxes", FontTestSupport.Load(builder).FamilyName);

        // A font without name table has empty names.
        builder.OmittedTables.Add("name");
        var unnamed = FontTestSupport.Load(builder);
        Assert.Equal("", unnamed.FamilyName);
        Assert.Equal("", unnamed.SubfamilyName);
        Assert.Null(unnamed.PostScriptName);
    }

    [Fact]
    public void MacintoshNamesAreDecodedFromMacRoman()
    {
        // A few characters of the upper half, from the mapping the Unicode Consortium publishes (MAC/ROMAN.TXT):
        // 0x8E is e acute, 0xDB the euro sign, 0xCA the no-break space, 0xF0 the Apple logo (a private use character).
        Assert.Equal("Caf\u00E9 \u20AC\u00A0\uF8FF", NameTable.DecodeMacintoshRoman([(byte)'C', (byte)'a', (byte)'f', 0x8E, (byte)' ', 0xDB, 0xCA, 0xF0]));
        Assert.Equal("", NameTable.DecodeMacintoshRoman([]));

        // Every byte, against the code page 10000 of the framework. It differs from the mapping Apple publishes for one
        // byte, 0xBD: the ohm sign (U+2126) where Apple has the Greek capital omega (U+03A9), its canonical equivalent.
        // The library follows Apple, as Python's mac_roman codec does for the 256 bytes.
        var bytes = Enumerable.Range(0, 256).Select(value => (byte)value).ToArray();
        var framework = CodePagesEncodingProvider.Instance.GetEncoding(10000)!.GetString(bytes);
        var decoded = NameTable.DecodeMacintoshRoman(bytes);
        var differences = Enumerable.Range(0, 256).Where(value => framework[value] != decoded[value]).Select(value => $"{value:X2}:{(int)decoded[value]:X4}/{(int)framework[value]:X4}").ToArray();
        Assert.Equal(new[] { "BD:03A9/2126" }, differences);

        // Through a font: the builder writes its Macintosh names in ASCII.
        var builder = FontSamples.Boxes();
        builder.OmitWindowsNames = true;
        Assert.Equal("MeziantouBoxes-Regular", FontTestSupport.Load(builder).PostScriptName);
    }

    [Fact]
    public void AnEmptyNameIsIgnored()
    {
        var builder = FontSamples.Boxes();
        builder.RawTables["name"] = WriteNameTable((0, 3, 0, 1, "Good"), (3, 1, 0x0409, 1, ""), (3, 1, 0x0409, 2, ""));
        var font = FontTestSupport.Load(builder);

        Assert.Equal("Good", font.FamilyName);
        Assert.Equal("", font.SubfamilyName);

        using var directory = new TemporaryFontDirectory();
        directory.Write("empty-name.ttf", builder.Build());
        Assert.Equal("Good", Assert.Single(SystemFontCollection.Create([directory.Path]).Fonts).FamilyName);
    }

    [Theory]
    [InlineData(0, 5)]
    [InlineData(1, 1)]
    [InlineData(9, 9)]
    [InlineData(10, 5)]
    [InlineData(0xFFFF, 5)]
    public void AWidthClassThatDoesNotExistIsTheNormalOne(int value, int expected)
    {
        var builder = FontSamples.Boxes();
        builder.WidthClass = value;
        Assert.Equal(expected, FontTestSupport.Load(builder).Face.WidthClass);

        using var directory = new TemporaryFontDirectory();
        directory.Write("width.ttf", builder.Build());
        Assert.Equal(expected, Assert.Single(SystemFontCollection.Create([directory.Path]).Fonts).WidthClass);
    }

    [Fact]
    public void ANameWhoseStringIsOutsideTheTableIsIgnored()
    {
        // The Windows name starts outside the table: the name of the Unicode platform is used instead.
        var table = WriteNameTable((0, 3, 0, 1, "Unicode"), (3, 1, 0x0409, 1, "Windows"), (3, 1, 0x0409, 4, "Full"));
        Assert.Equal("Windows", NameTable.Find(table, NameTable.FamilyName));
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(6 + 12 + 10), 0xFFFF);
        Assert.Equal("Unicode", NameTable.Find(table, NameTable.FamilyName));
        var names = new List<string>();
        NameTable.FindAll(table, NameTable.FamilyName, names);
        Assert.Equal(["Unicode"], names);

        // The only full name ends outside the table: the font has none.
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(6 + 24 + 8), 0x0100);
        Assert.Null(NameTable.Find(table, NameTable.FullName));
        names.Clear();
        NameTable.FindAll(table, NameTable.FullName, names);
        Assert.Empty(names);

        // Through a variable font (a fuzzing finding): the names of an axis, of an instance and of the family are
        // outside the table. The font is still loaded, without these names.
        var font = Font.Load(MoveNamesOutsideTheTable(FontSamples.Variable().Build(), "Weight", "Bold", "MeziantouVariable-Bold", "Meziantou Variable"));
        Assert.Equal("", font.FamilyName);
        Assert.Equal(["wght (wght): 100 to 900, 400 by default", "wdth (Width): 50 to 200, 100 by default"], font.VariationAxes.Select(axis => axis.ToString()));
        Assert.Equal(["Light", "", "Wide"], font.NamedInstances.Select(instance => instance.Name));
        Assert.All(font.NamedInstances, instance => Assert.Null(instance.PostScriptName));
    }

    [Fact]
    public void TheValuesOfANameAreBoundedByTheTable()
    {
        // Family names of the Windows platform whose strings are windows of a storage of distinct characters.
        static List<string> FindAll(int storageLength, IEnumerable<(int Offset, int Length)> strings)
        {
            var records = strings.ToArray();
            var storageOffset = 6 + (records.Length * 12);
            var table = new byte[storageOffset + storageLength];
            BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(2), (ushort)records.Length);
            BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(4), (ushort)storageOffset);
            for (var i = 0; i < records.Length; i++)
            {
                var record = table.AsSpan(6 + (i * 12), 12);
                BinaryPrimitives.WriteUInt16BigEndian(record, 3);
                BinaryPrimitives.WriteUInt16BigEndian(record[2..], 1);
                BinaryPrimitives.WriteUInt16BigEndian(record[4..], (ushort)i);
                BinaryPrimitives.WriteUInt16BigEndian(record[6..], NameTable.FamilyName);
                BinaryPrimitives.WriteUInt16BigEndian(record[8..], (ushort)records[i].Length);
                BinaryPrimitives.WriteUInt16BigEndian(record[10..], (ushort)records[i].Offset);
            }

            for (var i = 0; i < storageLength / 2; i++)
            {
                BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(storageOffset + (i * 2)), (ushort)(0x4E00 + i));
            }

            var names = new List<string>();
            NameTable.FindAll(table, NameTable.FamilyName, names);
            return names;
        }

        // 5,000 values, each once, in the order of the records.
        var distinct = FindAll(10_000, Enumerable.Range(0, 5000).Select(i => (i * 2, 2)));
        Assert.Equal(Enumerable.Range(0, 5000).Select(i => ((char)(0x4E00 + i)).ToString()), distinct);

        // Records that share their string: one value.
        Assert.Equal(["\u4E00\u4E01"], FindAll(4, Enumerable.Repeat((0, 4), 5000)));

        // Strings that overlap: 1,024 strings of 2,048 bytes in a table of 16,390 bytes. The values stop when their
        // strings are longer, together, than the table: 8 of them.
        var overlapping = FindAll(4096, Enumerable.Range(0, 1024).Select(i => (i * 2, 2048)));
        Assert.HasCount(8, overlapping);
        Assert.Equal(new string([.. Enumerable.Range(0, 1024).Select(i => (char)(0x4E00 + 7 + i))]), overlapping[7]);
    }

    [Fact]
    public void TheMetricsAreInFontUnitsAndScaleWithTheSize()
    {
        var font = FontTestSupport.Load(FontSamples.Boxes());

        var metrics = font.Metrics;
        Assert.Equal(832, metrics.Ascent);
        Assert.Equal(192, metrics.Descent);
        Assert.Equal(0, metrics.LineGap);
        Assert.Equal(1024, metrics.LineHeight);
        Assert.Equal(768, metrics.CapHeight);
        Assert.Equal(512, metrics.XHeight);
        Assert.Equal(128, metrics.UnderlinePosition);
        Assert.Equal(64, metrics.UnderlineThickness);
        Assert.Equal(256, metrics.StrikethroughPosition);
        Assert.Equal(64, metrics.StrikethroughThickness);

        // 1024 units per em at 16 pixels: 64 units per pixel.
        var scaled = font.GetMetrics(16);
        Assert.Equal(13, scaled.Ascent);
        Assert.Equal(3, scaled.Descent);
        Assert.Equal(16, scaled.LineHeight);
        Assert.Equal(12, scaled.CapHeight);
        Assert.Equal(2, scaled.UnderlinePosition);
        Assert.Equal(1, scaled.UnderlineThickness);
        Assert.Equal(4, scaled.StrikethroughPosition);

        Assert.Equal(metrics, font.GetMetrics(1024));
        Assert.True(metrics != scaled);
        Assert.False(metrics.Equals((object)scaled));
        Assert.Equal(metrics.GetHashCode(), font.GetMetrics(1024).GetHashCode());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(65536.5)]
    public void TheSizeOfAFontIsValidated(double size)
    {
        var font = FontTestSupport.Load(FontSamples.Boxes());

        Assert.Throws<ArgumentOutOfRangeException>(nameof(size), () => font.GetMetrics(size));
    }

    [Fact]
    public void TheBaselinesOfAScriptComeFromTheBaseTable()
    {
        // The values of the reference shaper (hb-info --list-baselines): the horizontal axis gives heights above the
        // baseline, the vertical axis distances from the left of the glyphs. The font gives no top of the
        // ideographic em box: the middle of the box is half an em above its bottom.
        var fonts = FixtureRoot.GetDirectory() / "fonts";
        var face = Font.Load(fonts / "noto-sans-cjk" / "NotoSansCJKjp-Regular.subset.otf").Face;
        Assert.Equal((0, -74, 834, -120), GetBaselines(face, isVertical: false, UnicodeScript.Han));
        Assert.Equal((0, -74, 834, -120), GetBaselines(face, isVertical: false, UnicodeScript.Latin));
        Assert.Equal((120, 46, 954, 0), GetBaselines(face, isVertical: true, UnicodeScript.Han));
        Assert.False(face.TryGetBaseline(isVertical: false, GetScripts(UnicodeScript.Han), BaseTable.IdeographicTop, out _));
        Assert.True(face.TryGetIdeographicCenter(isVertical: false, GetScripts(UnicodeScript.Latin), out var center));
        Assert.Equal(380, center);
        Assert.True(face.TryGetIdeographicCenter(isVertical: true, GetScripts(UnicodeScript.Han), out center));
        Assert.Equal(500, center);

        // An instance of a variable font varies the baselines by the deltas of the variation store of the table
        var variable = Font.Load(fonts / "noto-sans-cjk-variable" / "NotoSansCJKjp-Variable.subset.otf");
        foreach (var (variations, horizontal, vertical) in ((string, (int, int, int, int), (int, int, int, int))[])
            [
                ("wght=100", (0, -67, 827, -120), (120, 53, 947, 0)),
                ("wght=650", (0, -87, 847, -120), (120, 33, 967, 0)),
                ("wght=900", (0, -94, 854, -120), (120, 26, 974, 0)),
            ])
        {
            var instance = FontTestSupport.WithVariations(variable, variations).Face;
            Assert.Equal(horizontal, GetBaselines(instance, isVertical: false, UnicodeScript.Han));
            Assert.Equal(vertical, GetBaselines(instance, isVertical: true, UnicodeScript.Han));
        }

        // A font without the table has no baselines
        var boxes = FontTestSupport.Load(FontSamples.Boxes()).Face;
        Assert.False(boxes.TryGetBaseline(isVertical: false, GetScripts(UnicodeScript.Latin), BaseTable.Roman, out _));
        Assert.False(boxes.TryGetIdeographicCenter(isVertical: false, GetScripts(UnicodeScript.Latin), out _));

        static (int Roman, int FaceBottom, int FaceTop, int Bottom) GetBaselines(FontFace face, bool isVertical, UnicodeScript script)
        {
            var scripts = GetScripts(script);
            Assert.True(face.TryGetBaseline(isVertical, scripts, BaseTable.Roman, out var roman));
            Assert.True(face.TryGetBaseline(isVertical, scripts, ShapingFeature.ToTag("icfb"), out var faceBottom));
            Assert.True(face.TryGetBaseline(isVertical, scripts, ShapingFeature.ToTag("icft"), out var faceTop));
            Assert.True(face.TryGetBaseline(isVertical, scripts, BaseTable.IdeographicBottom, out var bottom));
            return (roman, faceBottom, faceTop, bottom);
        }

        static uint[] GetScripts(UnicodeScript script)
        {
            var tags = new uint[OpenTypeScript.MaxTagCount];
            return tags[..OpenTypeScript.GetTags(script, tags)];
        }
    }

    [Fact]
    public void TheVerticalMetricsComeFromTheTableTheFontDesignates()
    {
        FontBuilder Create()
        {
            var builder = FontSamples.Boxes();
            builder.Ascender = 900;
            builder.Descender = -300;
            builder.LineGap = 10;
            builder.TypoAscender = 700;
            builder.TypoDescender = -100;
            builder.TypoLineGap = 20;
            builder.WinAscent = 1000;
            builder.WinDescent = 400;
            return builder;
        }

        // The horizontal header by default.
        var metrics = FontTestSupport.Load(Create()).Metrics;
        Assert.Equal((900, 300, 10), (metrics.Ascent, metrics.Descent, metrics.LineGap));
        Assert.Equal(new FontLineMetrics(900, -300, 10), FontTestSupport.Load(Create()).Face.GetLineMetrics());

        // The typographic values when the font asks for them.
        var typographic = Create();
        typographic.UseTypoMetrics = true;
        metrics = FontTestSupport.Load(typographic).Metrics;
        Assert.Equal((700, 100, 20), (metrics.Ascent, metrics.Descent, metrics.LineGap));
        Assert.Equal(new FontLineMetrics(700, -100, 20), FontTestSupport.Load(typographic).Face.GetLineMetrics());

        // The typographic values when the horizontal header is empty.
        var withoutHeader = Create();
        withoutHeader.Ascender = 0;
        withoutHeader.Descender = 0;
        metrics = FontTestSupport.Load(withoutHeader).Metrics;
        Assert.Equal((700, 100, 20), (metrics.Ascent, metrics.Descent, metrics.LineGap));
        Assert.Equal(new FontLineMetrics(700, -100, 20), FontTestSupport.Load(withoutHeader).Face.GetLineMetrics());

        // The Windows values when nothing else is declared.
        var windowsOnly = Create();
        windowsOnly.Ascender = 0;
        windowsOnly.Descender = 0;
        windowsOnly.TypoAscender = 0;
        windowsOnly.TypoDescender = 0;
        metrics = FontTestSupport.Load(windowsOnly).Metrics;
        Assert.Equal((1000, 400, 0), (metrics.Ascent, metrics.Descent, metrics.LineGap));
        Assert.Equal(new FontLineMetrics(1000, -400, 0), FontTestSupport.Load(windowsOnly).Face.GetLineMetrics());
    }

    [Theory]
    [InlineData(0, false, 400)]
    [InlineData(1001, false, 400)]
    [InlineData(13621, true, 700)]
    [InlineData(1, false, 1)]
    [InlineData(1000, false, 1000)]
    public void AWeightClassThatIsNotAWeightComesFromTheFontHeader(int weightClass, bool isBold, int expected)
    {
        var builder = FontSamples.Boxes();
        builder.WeightClass = weightClass;
        builder.IsBold = isBold;

        Assert.Equal(expected, FontTestSupport.Load(builder).Weight);
    }

    [Fact]
    public void AFontWithoutOs2OrPostTableHasDefaultLines()
    {
        var builder = FontSamples.Boxes();
        builder.OmitOs2 = true;
        builder.OmittedTables.Add("post");
        builder.IsBold = true;

        var font = FontTestSupport.Load(builder);

        // The weight and the style then come from the font header; the lines are fractions of the em (1024 units).
        Assert.Equal(700, font.Weight);
        var metrics = font.Metrics;
        Assert.Equal(832, metrics.Ascent);
        Assert.Equal(192, metrics.Descent);
        Assert.Equal(0, metrics.CapHeight);
        Assert.Equal(0, metrics.XHeight);
        Assert.Equal(128, metrics.UnderlinePosition);
        Assert.Equal(64, metrics.UnderlineThickness);
        Assert.Equal(320, metrics.StrikethroughPosition);
        Assert.Equal(64, metrics.StrikethroughThickness);
    }

    [Theory]
    [InlineData((int)FontCmapFormats.Format4, false)]
    [InlineData((int)FontCmapFormats.Format4, true)]
    [InlineData((int)FontCmapFormats.Format12, false)]
    [InlineData((int)(FontCmapFormats.Format4 | FontCmapFormats.Format12), false)]
    [InlineData((int)(FontCmapFormats.MacintoshFormat6 | FontCmapFormats.Format4), false)]
    public void TheCharacterMapIsReadFromEveryFormat(int formats, bool useGlyphIdArray)
    {
        // The formats are an internal enumeration of the font builder: the theory takes its value.
        var builder = FontSamples.Boxes();
        builder.CmapFormats = (FontCmapFormats)formats;
        builder.Cmap4UsesGlyphIdArray = useGlyphIdArray;
        var font = FontTestSupport.Load(builder);

        foreach (var (codePoint, glyph) in builder.CharacterMap)
        {
            Assert.Equal(glyph, font.Face.MapCodePoint(codePoint));
            Assert.True(font.ContainsGlyph(new Rune(codePoint)));
        }

        // Characters around the mapped ones, and outside the Basic Multilingual Plane.
        foreach (var codePoint in (int[])[0, 0x1F, 0x21, 0x40, 0x47, 0x62, 0x9F, 0xA1, 0xC0, 0xC2, 0x300, 0x302, 0x200F, 0x2011, 0xFFFF, 0x10000, 0x1F600, 0x10FFFF])
        {
            Assert.Equal(0, font.Face.MapCodePoint(codePoint));
            Assert.False(font.ContainsGlyph(new Rune(codePoint)));
        }

        Assert.Equal(0, font.Face.MapCodePoint(-1));
        Assert.Equal(0, font.Face.MapCodePoint(0x110000));
    }

    [Fact]
    public void ACharacterMapOfTheFullRepertoireMapsSupplementaryCharacters()
    {
        var builder = FontSamples.Boxes();
        builder.CmapFormats = FontCmapFormats.Format4 | FontCmapFormats.Format12;
        builder.CharacterMap[0x1F600] = FontSamples.BoxA;
        builder.CharacterMap[0x1F601] = FontSamples.BoxB;
        builder.CharacterMap[0x10FFFF] = FontSamples.BoxC;
        var font = FontTestSupport.Load(builder);

        Assert.Equal(FontSamples.BoxA, font.Face.MapCodePoint(0x1F600));
        Assert.Equal(FontSamples.BoxB, font.Face.MapCodePoint(0x1F601));
        Assert.Equal(FontSamples.BoxC, font.Face.MapCodePoint(0x10FFFF));
        Assert.Equal(0, font.Face.MapCodePoint(0x1F602));
        Assert.Equal(FontSamples.BoxA, font.Face.MapCodePoint('A'));
    }

    [Fact]
    public void AGlyphOfTheFullRepertoirePastTheLastGlyphIdIsMissing()
    {
        var builder = FontSamples.Boxes();
        builder.CmapFormats = FontCmapFormats.Format12;
        var codePoint = 0;
        var data = FontTestSupport.PatchTable(builder.Build(), "cmap", table =>
        {
            // The last group starts at the last glyph ID of 32 bits: its third character would wrap around to glyph 1.
            for (var i = 0; i < BinaryPrimitives.ReadUInt16BigEndian(table[2..]); i++)
            {
                var subtable = table[(int)BinaryPrimitives.ReadUInt32BigEndian(table[(8 + (i * 8))..])..];
                if (BinaryPrimitives.ReadUInt16BigEndian(subtable) is 12)
                {
                    var group = subtable[(16 + ((int)(BinaryPrimitives.ReadUInt32BigEndian(subtable[12..]) - 1) * 12))..];
                    codePoint = (int)BinaryPrimitives.ReadUInt32BigEndian(group) + 2;
                    BinaryPrimitives.WriteUInt32BigEndian(group[4..], (uint)codePoint);
                    BinaryPrimitives.WriteUInt32BigEndian(group[8..], uint.MaxValue);
                }
            }
        });
        var font = Font.Load(data);

        Assert.NotEqual(0, codePoint);
        Assert.Equal(0, font.Face.MapCodePoint(codePoint));
        Assert.Equal(FontSamples.BoxA, font.Face.MapCodePoint('A'));
    }

    [Fact]
    public void AManyToOneCharacterMapGivesARangeOneGlyph()
    {
        // Format 13: a "last resort" map, where every character of a range has the same glyph.
        var builder = FontSamples.Boxes();
        builder.CmapFormats = FontCmapFormats.Format13;
        builder.CharacterMap.Clear();
        for (var codePoint = 0x4E00; codePoint <= 0x4E0F; codePoint++)
        {
            builder.CharacterMap[codePoint] = FontSamples.BoxA;
        }

        builder.CharacterMap[0x4E10] = FontSamples.BoxB;
        var font = FontTestSupport.Load(builder);

        Assert.Equal(FontSamples.BoxA, font.Face.MapCodePoint(0x4E00));
        Assert.Equal(FontSamples.BoxA, font.Face.MapCodePoint(0x4E0F));
        Assert.Equal(FontSamples.BoxB, font.Face.MapCodePoint(0x4E10));
        Assert.Equal(0, font.Face.MapCodePoint(0x4E11));
    }

    [Fact]
    public void AMacintoshCharacterMapIsReadWithTheCodesOfMacintoshRoman()
    {
        // One glyph per code of the encoding, from 1 to 255
        var builder = FontSamples.Boxes();
        while (builder.Glyphs.Count < 256)
        {
            builder.AddGlyph(FontGlyph.Empty(500));
        }

        builder.RawTables["cmap"] = WriteCharacterMaps((1, 0, WriteFormat0([.. Enumerable.Range(0, 256).Select(code => (byte)code)])));
        var face = FontTestSupport.Load(builder).Face;

        Assert.Equal('A', face.MapCodePoint('A'));
        Assert.Equal(0x8E, face.MapCodePoint('é'));
        Assert.Equal(0xA0, face.MapCodePoint('†'));
        Assert.Equal(0xC1, face.MapCodePoint('¡'));
        Assert.Equal(0xCA, face.MapCodePoint(0xA0));
        Assert.Equal(0xDB, face.MapCodePoint('€'));
        Assert.Equal(0xDE, face.MapCodePoint(0xFB01));

        // Every code is the one of its character, and no other character has a glyph
        var codes = NameTable.DecodeMacintoshRoman([.. Enumerable.Range(0, 256).Select(code => (byte)code)]);
        Assert.Equal(255, AssertCharacterMap(face));
        for (var code = 0; code < 256; code++)
        {
            Assert.Equal(code, face.MapCodePoint(codes[code]));
        }

        // The other formats have the same codes: 0x80 to 0x82 are not the characters U+0080 to U+0082
        foreach (var subtable in (byte[][])[WriteFormat4(('A', 'C', 2), (0x80, 0x82, 5)), WriteGroups(12, ('A', 'C', 2), (0x80, 0x82, 5)), WriteGroups(13, ('A', 'C', 2), (0x80, 0x82, 5))])
        {
            var other = LoadWithCharacterMap(WriteCharacterMaps((1, 0, subtable)));
            Assert.Equal(2, other.MapCodePoint('A'));
            Assert.Equal(5, other.MapCodePoint('Ä'));
            Assert.Equal(0, other.MapCodePoint(0x80));
            Assert.Equal(6, AssertCharacterMap(other));
        }
    }

    [Fact]
    public void ASymbolFontMapsItsCharactersFromThePrivateUseArea()
    {
        var symbol = WriteFormat4((0xF041, 0xF043, FontSamples.BoxA));
        var other = WriteFormat4(('B', 'B', FontSamples.FrameE), (0x3B1, 0x3B1, FontSamples.TriangleD));

        // The symbol encoding alone, and with the same subtable for the Unicode platform
        foreach (var map in (byte[][])[WriteCharacterMaps((3, 0, symbol)), WriteCharacterMaps((0, 3, symbol), (3, 0, symbol)), WriteCharacterMaps((1, 0, WriteFormat0(new byte[256])), (3, 0, symbol))])
        {
            var face = LoadWithCharacterMap(map);
            Assert.Equal(FontSamples.BoxA, face.MapCodePoint('A'));
            Assert.Equal(FontSamples.BoxA, face.MapCodePoint(0xF041));
            Assert.Equal(FontSamples.BoxB, face.MapCodePoint('B'));
            Assert.Equal(0, face.MapCodePoint('D'));
            Assert.Equal(6, AssertCharacterMap(face));
        }

        // Another subtable for the Unicode platform: its characters are the first choice
        var mixed = LoadWithCharacterMap(WriteCharacterMaps((0, 3, other), (3, 0, symbol)));
        Assert.Equal(FontSamples.BoxA, mixed.MapCodePoint('A'));
        Assert.Equal(FontSamples.FrameE, mixed.MapCodePoint('B'));
        Assert.Equal(FontSamples.BoxB, mixed.MapCodePoint(0xF042));
        Assert.Equal(FontSamples.TriangleD, mixed.MapCodePoint(0x3B1));
        Assert.Equal(7, AssertCharacterMap(mixed));

        // A font with a Unicode encoding for Windows is not a symbol font
        var unicode = LoadWithCharacterMap(WriteCharacterMaps((3, 0, symbol), (3, 1, other)));
        Assert.Equal(0, unicode.MapCodePoint('A'));
        Assert.Equal(0, unicode.MapCodePoint(0xF041));
        Assert.Equal(2, AssertCharacterMap(unicode));

        // A malformed symbol subtable is ignored when it is not the only one
        var malformed = (byte[])symbol.Clone();
        BinaryPrimitives.WriteUInt16BigEndian(malformed.AsSpan(6), 0xFFFE);
        Assert.Equal(2, AssertCharacterMap(LoadWithCharacterMap(WriteCharacterMaps((0, 3, other), (3, 0, malformed)))));
        Assert.Throws<InvalidFontException>(() => LoadWithCharacterMap(WriteCharacterMaps((3, 0, malformed))));
    }

    [Fact]
    public void AFontWithoutASupportedCharacterMapIsLoadedAndMapsNoCharacter()
    {
        // Shift-JIS, PRC, Big5, Wansung and Johab for Windows, Japanese for Macintosh, the formats 2 and 8, and no subtable
        var subtable = WriteFormat4(('A', 'C', FontSamples.BoxA));
        var unsupportedFormat = new byte[1024];
        BinaryPrimitives.WriteUInt16BigEndian(unsupportedFormat, 2);
        var otherUnsupportedFormat = new byte[16 * 1024];
        BinaryPrimitives.WriteUInt16BigEndian(otherUnsupportedFormat, 8);
        using var directory = new TemporaryFontDirectory();
        foreach (var map in (byte[][])
        [
            WriteCharacterMaps((3, 2, subtable)), WriteCharacterMaps((3, 3, subtable)), WriteCharacterMaps((3, 4, subtable)),
            WriteCharacterMaps((3, 5, subtable)), WriteCharacterMaps((3, 6, subtable)), WriteCharacterMaps((1, 1, subtable)),
            WriteCharacterMaps((3, 1, unsupportedFormat)), WriteCharacterMaps((3, 10, otherUnsupportedFormat)), WriteCharacterMaps(),
        ])
        {
            var builder = FontSamples.Boxes();
            builder.RawTables["cmap"] = map;
            var font = FontTestSupport.Load(builder);

            Assert.Equal(0, AssertCharacterMap(font.Face));
            Assert.False(font.ContainsGlyph(new Rune('A')));
            Assert.Equal("M128,0L128,768L896,768L896,0L128,0Z", FontTestSupport.GetOutline(font, FontSamples.BoxA));

            var path = directory.Write("font.ttf", builder.Build());
            Assert.False(Assert.Single(SystemFontCollection.Create([path]).Fonts).Covers(new Rune('A')));
        }

        // A supported subtable next to it is used
        Assert.Equal(3, AssertCharacterMap(LoadWithCharacterMap(WriteCharacterMaps((3, 1, subtable), (3, 2, unsupportedFormat)))));

        // The full repertoire for Windows in a format of the Basic Multilingual Plane
        Assert.Equal(3, AssertCharacterMap(LoadWithCharacterMap(WriteCharacterMaps((3, 10, subtable)))));
    }

    [Fact]
    public void TheCoveredRangesAreTheMappedCharacters()
    {
        var last = FontSamples.Boxes().Glyphs.Count - 1;

        // In order: contiguous ranges, a range that starts with the glyph 0, one that goes past the last glyph, one outside of the font
        Check(WriteFormat4(('A', 'C', 2), ('D', 'F', 1), (0x100, 0x120, last - 3), (0x200, 0x210, last + 5), (0xFFF0, 0xFFFF, 1)), 3, 1);
        Check(WriteGroups(12, ('A', 'C', 2), ('D', 'F', 0), (0x100, 0x120, last - 3), (0x200, 0x210, last + 5), (0x1FFFF, 0x20002, 1), (0x10FFFE, 0x110005, 3)), 3, 10);
        Check(WriteGroups(13, ('A', 'C', 2), ('D', 'F', 0), (0x100, 0x120, last), (0x200, 0x210, last + 5), (0x1FFFF, 0x20002, 1), (0x10FFFE, 0x110005, 3)), 3, 10);

        // Out of order, overlapping or inverted: what a search finds is what counts
        Check(WriteFormat4((0x100, 0x120, 2), ('A', 'Z', 1), (0x110, 0x140, 1)), 3, 1);
        Check(WriteFormat4(('Z', 'A', 2), ('a', 'c', 1)), 3, 1);
        Check(WriteGroups(12, (0x100, 0x120, 1), ('A', 'Z', 1), (0x110, 0x140, 1)), 3, 10);
        Check(WriteGroups(13, ('A', 0x1FFFF, 1), ('B', 'C', 0), (0x20000, 0x20005, 2)), 3, 10);
        Check(WriteGroups(12, (0x110000, uint.MaxValue, 1)), 3, 10);

        // A format 6 subtable of three characters from U+FFFF: the ones after it do not have 16 bits
        Check([0, 6, 0, 16, 0, 0, 0xFF, 0xFF, 0, 3, 0, 1, 0, 2, 0, 3], 3, 1);

        static void Check(byte[] subtable, int platform, int encoding)
            => AssertCharacterMap(LoadWithCharacterMap(WriteCharacterMaps((platform, encoding, subtable))));
    }

    [Fact]
    public void ThePagesOfTheSupplementaryPlanesAreKeptApart()
    {
        // The same low 16 bits in the Basic Multilingual Plane and in three other planes
        var face = LoadWithCharacterMap(WriteCharacterMaps((3, 10, WriteGroups(12, (0x4100, 0x4100, 1), (0x14100, 0x14100, 2), (0x24100, 0x24100, 3), (0x104100, 0x104100, 4)))));
        for (var pass = 0; pass < 2; pass++)
        {
            Assert.Equal([1, 2, 3, 0, 4, 0], new[] { 0x4100, 0x14100, 0x24100, 0x34100, 0x104100, 0x104101 }.Select(face.MapCodePoint).ToArray());
        }

        // A subtable of 16-bit characters does not map the characters of the other planes to their low 16 bits
        var basic = LoadWithCharacterMap(WriteCharacterMaps((3, 1, WriteFormat4((0x4100, 0x4100, 1)))));
        Assert.Equal([1, 0, 0], new[] { 0x4100, 0x14100, 0x104100 }.Select(basic.MapCodePoint).ToArray());
    }

    [Fact]
    public void VariationSequencesAreReadFromTheFormat14Subtable()
    {
        var builder = FontSamples.Boxes();
        builder.CmapFormats = FontCmapFormats.Format4 | FontCmapFormats.Format14;
        builder.VariationSequences[(0xFE00, 'A')] = FontSamples.BoxB;
        builder.VariationSequences[(0xFE00, 'B')] = -1;
        builder.VariationSequences[(0xFE00, 'C')] = -1;
        builder.VariationSequences[(0xFE0F, 'A')] = -1;
        builder.VariationSequences[(0xE0100, 'a')] = FontSamples.BoxC;
        var font = FontTestSupport.Load(builder);

        Assert.Equal(CmapVariation.Glyph, font.Face.MapVariation('A', 0xFE00, out var glyph));
        Assert.Equal(FontSamples.BoxB, glyph);
        Assert.Equal(CmapVariation.UseDefault, font.Face.MapVariation('B', 0xFE00, out glyph));
        Assert.Equal(0, glyph);
        Assert.Equal(CmapVariation.UseDefault, font.Face.MapVariation('C', 0xFE00, out _));
        Assert.Equal(CmapVariation.NotFound, font.Face.MapVariation('D', 0xFE00, out _));
        Assert.Equal(CmapVariation.UseDefault, font.Face.MapVariation('A', 0xFE0F, out _));
        Assert.Equal(CmapVariation.NotFound, font.Face.MapVariation('B', 0xFE0F, out _));
        Assert.Equal(CmapVariation.Glyph, font.Face.MapVariation('a', 0xE0100, out glyph));
        Assert.Equal(FontSamples.BoxC, glyph);
        Assert.Equal(CmapVariation.NotFound, font.Face.MapVariation('a', 0xE0101, out _));
        Assert.Equal(CmapVariation.NotFound, font.Face.MapVariation(0x110000, 0xFE00, out _));

        // A font without the subtable supports no sequence.
        var plain = FontTestSupport.Load(FontSamples.Boxes());
        Assert.Equal(CmapVariation.NotFound, plain.Face.MapVariation('A', 0xFE00, out _));
    }

    [Fact]
    public void TheLegacyKerningTableGivesPairAdjustments()
    {
        var builder = FontSamples.Boxes();
        var font = FontTestSupport.Load(builder);
        Assert.True(font.Face.HasLegacyKerning);
        Assert.Equal(-128, font.Face.GetLegacyKerning(FontSamples.BoxA, FontSamples.BoxB));
        Assert.Equal(64, font.Face.GetLegacyKerning(FontSamples.BoxB, FontSamples.BoxA));
        Assert.Equal(0, font.Face.GetLegacyKerning(FontSamples.BoxA, FontSamples.BoxA));
        Assert.Equal(0, font.Face.GetLegacyKerning(FontSamples.BoxA, 500));
        Assert.Equal(0, font.Face.GetLegacyKerning(-1, FontSamples.BoxB));
        Assert.False(FontTestSupport.Load(FontSamples.Curves()).Face.HasLegacyKerning);

        // Many pairs: every one is found by the search.
        builder = FontSamples.Boxes();
        builder.KerningPairs.Clear();
        for (var left = 0; left < 13; left++)
        {
            for (var right = 0; right < 13; right++)
            {
                builder.KerningPairs[(left, right)] = (left * 13) + right - 80;
            }
        }

        font = FontTestSupport.Load(builder);
        for (var left = 0; left < 13; left++)
        {
            for (var right = 0; right < 13; right++)
            {
                Assert.Equal((left * 13) + right - 80, font.Face.GetLegacyKerning(left, right));
            }
        }
    }

    [Fact]
    public void OnlyTheHorizontalPairsOfTheKerningTableAreUsed()
    {
        // A subtable: version, length, coverage (format in the high byte), then for the format 0 the number of pairs,
        // three search fields, and the pairs: left glyph, right glyph, value.
        static byte[] Subtable(int coverage, params (int Left, int Right, int Value)[] pairs)
        {
            var writer = new FontWriter();
            writer.UInt16(0);
            writer.UInt16((14 + (pairs.Length * 6)) & 0xFFFF);
            writer.UInt16(coverage);
            writer.UInt16(pairs.Length);
            writer.Zeros(6);
            foreach (var (left, right, value) in pairs)
            {
                writer.UInt16(left);
                writer.UInt16(right);
                writer.Int16(value);
            }

            return writer.ToArray();
        }

        static Font Load(params byte[][] subtables)
        {
            var builder = FontSamples.Boxes();
            builder.RawTables["kern"] = [0, 0, (byte)(subtables.Length >> 8), (byte)subtables.Length, .. subtables.SelectMany(subtable => subtable)];
            return FontTestSupport.Load(builder);
        }

        const int Horizontal = 0x0001;
        const int Minimum = 0x0002;
        const int CrossStream = 0x0004;
        const int Override = 0x0008;

        // The values of several subtables add up; a subtable can replace what the previous ones gave.
        var font = Load(Subtable(Horizontal, (2, 3, -100), (2, 4, 10)), Subtable(Horizontal, (2, 3, 30), (5, 6, 7)));
        Assert.Equal(-70, font.Face.GetLegacyKerning(2, 3));
        Assert.Equal(10, font.Face.GetLegacyKerning(2, 4));
        Assert.Equal(7, font.Face.GetLegacyKerning(5, 6));
        font = Load(Subtable(Horizontal, (2, 3, -100), (2, 4, 10)), Subtable(Horizontal | Override, (2, 3, 30)));
        Assert.Equal(30, font.Face.GetLegacyKerning(2, 3));
        Assert.Equal(10, font.Face.GetLegacyKerning(2, 4));

        // Vertical kerning, minimum values, cross-stream values and the class-based format 2 are not applied.
        font = Load(Subtable(0, (2, 3, 1)), Subtable(Horizontal | Minimum, (2, 3, 2)), Subtable(Horizontal | CrossStream, (2, 3, 4)), Subtable(Horizontal | 0x0200, (2, 3, 8)), Subtable(Horizontal, (2, 3, 16)));
        Assert.Equal(16, font.Face.GetLegacyKerning(2, 3));
        Assert.False(Load(Subtable(Horizontal | Minimum, (2, 3, 2))).Face.HasLegacyKerning);

        // The version 1.0 of the table, which Apple defines: a 32-bit header, then subtables with a 32-bit length, a
        // coverage (bit 15: vertical, the format in the low byte) and a tuple index. The pairs of format 0 are the ones
        // of version 0; a vertical subtable and a subtable of another format are skipped.
        static byte[] AppleSubtable(int coverage, params (int Left, int Right, int Value)[] pairs)
        {
            var writer = new FontWriter();
            writer.UInt32((uint)(16 + (pairs.Length * 6)));
            writer.UInt16(coverage);
            writer.UInt16(0);
            writer.UInt16(pairs.Length);
            writer.Zeros(6);
            foreach (var (left, right, value) in pairs)
            {
                writer.UInt16(left);
                writer.UInt16(right);
                writer.Int16(value);
            }

            return writer.ToArray();
        }

        var builder = FontSamples.Boxes();
        builder.RawTables["kern"] = [0, 1, 0, 0, 0, 0, 0, 3, .. AppleSubtable(0x8000, (2, 3, 1)), .. AppleSubtable(0x0002, (2, 3, 2)), .. AppleSubtable(0, (2, 3, 5))];
        Assert.Equal(5, FontTestSupport.Load(builder).Face.GetLegacyKerning(2, 3));
        builder.RawTables["kern"] = [0, 1, 0, 0, 0, 0, 0, 1, .. Subtable(Horizontal, (2, 3, 5))];
        Assert.False(FontTestSupport.Load(builder).Face.HasLegacyKerning);

        // A table too short for its header is not read.
        builder.RawTables["kern"] = [0, 0];
        Assert.False(FontTestSupport.Load(builder).Face.HasLegacyKerning);

        // A subtable that declares more pairs than the table holds is not used; the ones before it are.
        var truncated = Subtable(Horizontal, (2, 3, 5), (2, 4, 6));
        font = Load(Subtable(Horizontal, (2, 3, 1)), truncated[..^3]);
        Assert.Equal(1, font.Face.GetLegacyKerning(2, 3));
        Assert.Equal(0, font.Face.GetLegacyKerning(2, 4));

        // A single subtable whose 16-bit length cannot hold its pairs: the number of pairs is what counts. The font has
        // 113 glyphs, and the pairs are the first 11,000 of their combinations.
        var pairs = Enumerable.Range(0, 11000).Select(index => (Left: index / 113, Right: index % 113, Value: (index % 200) - 100)).ToArray();
        Assert.True(14 + (pairs.Length * 6) > ushort.MaxValue);
        builder = FontSamples.Boxes();
        for (var i = 0; i < 100; i++)
        {
            builder.AddGlyph(FontGlyph.Empty(500));
        }

        builder.RawTables["kern"] = [0, 0, 0, 1, .. Subtable(Horizontal, pairs)];
        font = FontTestSupport.Load(builder);
        Assert.Equal(-100, font.Face.GetLegacyKerning(0, 0));
        Assert.Equal(-88, font.Face.GetLegacyKerning(0, 12));
        Assert.Equal((10999 % 200) - 100, font.Face.GetLegacyKerning(97, 38));
        Assert.Equal(0, font.Face.GetLegacyKerning(97, 39));

        // With other subtables too: the length is the one of the pairs modulo 65,536. The subtable after it starts at the
        // end of the pairs, whether the pairs are used or not.
        builder.RawTables["kern"] = [0, 0, 0, 2, .. Subtable(Horizontal, pairs), .. Subtable(Horizontal, (0, 0, 7), (97, 39, 8))];
        font = FontTestSupport.Load(builder);
        Assert.Equal(-93, font.Face.GetLegacyKerning(0, 0));
        Assert.Equal((10999 % 200) - 100, font.Face.GetLegacyKerning(97, 38));
        Assert.Equal(8, font.Face.GetLegacyKerning(97, 39));
        builder.RawTables["kern"] = [0, 0, 0, 2, .. Subtable(Horizontal | Minimum, pairs), .. Subtable(Horizontal, (0, 0, 7))];
        Assert.Equal(7, FontTestSupport.Load(builder).Face.GetLegacyKerning(0, 0));
        Assert.False(KernTable.Read([0, 0, 0, 2, .. Subtable(Horizontal, pairs), .. Subtable(Horizontal, (0, 0, 7))]).HasCrossStreamKerning);
        Assert.True(KernTable.Read([0, 0, 0, 2, .. Subtable(Horizontal, pairs), .. Subtable(Horizontal | CrossStream, (0, 0, 7))]).HasCrossStreamKerning);

        // A length that is not the one of the pairs is the one the subtable declares.
        var padded = Subtable(Horizontal, (2, 3, 5));
        padded[3] += 2;
        font = Load([.. padded, 0, 0], Subtable(Horizontal, (2, 3, 1)));
        Assert.Equal(6, font.Face.GetLegacyKerning(2, 3));
    }

    [Fact]
    public void TheSubtablesOfTheKerningTableAreLimited()
    {
        // Every subtable is searched for each pair of glyphs of a text: a table with more subtables than any font has is
        // not used. The two versions of the table have the same limit.
        foreach (var isApple in new[] { false, true })
        {
            Assert.Equal(-KernTable.MaxSubtables, Load(isApple, KernTable.MaxSubtables).Face.GetLegacyKerning(2, 3));
            Assert.Equal(KernTable.MaxSubtables, Load(isApple, KernTable.MaxSubtables).Face.LegacyKerningSubtableCount);
            var font = Load(isApple, KernTable.MaxSubtables + 1);
            Assert.False(font.Face.HasLegacyKerning);
            Assert.Equal(0, font.Face.LegacyKerningSubtableCount);
        }

        // A subtable with one pair, which each table has many times.
        static Font Load(bool isApple, int count)
        {
            var writer = new FontWriter();
            if (isApple)
            {
                writer.UInt32(0x00010000);
                writer.UInt32((uint)count);
            }
            else
            {
                writer.UInt16(0);
                writer.UInt16(count);
            }

            for (var i = 0; i < count; i++)
            {
                if (isApple)
                {
                    writer.UInt32(22);
                    writer.UInt16(0);
                    writer.UInt16(0);
                }
                else
                {
                    writer.UInt16(0);
                    writer.UInt16(20);
                    writer.UInt16(1);
                }

                writer.UInt16(1);
                writer.Zeros(6);
                writer.UInt16(2);
                writer.UInt16(3);
                writer.Int16(-1);
            }

            var builder = FontSamples.Boxes();
            builder.RawTables["kern"] = writer.ToArray();
            return FontTestSupport.Load(builder);
        }
    }

    [Fact]
    public void TheCaretsOfALigatureAreReadFromTheGlyphDefinitionTable()
    {
        // A GDEF header (version 1.0) whose list of ligature carets covers two glyphs: the box A with two carets of
        // format 1 (a coordinate), the box B with a caret of format 2 (a point of the outline), which is not read.
        ushort[] gdef =
        [
            1, 0, 0, 0, 12, 0,

            // The list: the coverage, the number of ligatures and their offsets.
            30, 2, 8, 22,

            // The box A: two carets, then the carets.
            2, 6, 10, 1, 100, 1, 300,

            // The box B.
            1, 4, 2, 5,

            // The coverage, format 1.
            1, 2, FontSamples.BoxA, FontSamples.BoxB,
        ];
        var builder = FontSamples.Boxes();
        builder.RawTables["GDEF"] = [.. gdef.SelectMany(value => new[] { (byte)(value >> 8), (byte)value })];
        var face = FontTestSupport.Load(builder).Face;

        Span<int> carets = stackalloc int[4];
        Assert.Equal(2, face.GetLigatureCarets(FontSamples.BoxA, carets));
        Assert.Equal([100, 300], carets[..2].ToArray());
        Assert.Equal(0, face.GetLigatureCarets(FontSamples.BoxB, carets));
        Assert.Equal(0, face.GetLigatureCarets(FontSamples.BoxC, carets));
        Assert.Equal(0, face.GetLigatureCarets(10_000, carets));

        // The carets beyond the room given are left out.
        Assert.Equal(1, face.GetLigatureCarets(FontSamples.BoxA, carets[..1]));
        Assert.Equal(100, carets[0]);

        // A font without the table has no carets.
        Assert.Equal(0, FontTestSupport.Load(FontSamples.Boxes()).Face.GetLigatureCarets(FontSamples.BoxA, carets));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheAdvancesAreReadFromTheHorizontalMetrics(bool compact)
    {
        var builder = FontSamples.Boxes();
        builder.CompactHorizontalMetrics = compact;

        // Three trailing glyphs with the same advance: a compact table stores it once.
        builder.AddGlyph(FontGlyph.Rectangle(600, 0, 0, 100, 100));
        builder.AddGlyph(FontGlyph.Rectangle(600, 0, 0, 100, 100));
        builder.AddGlyph(FontGlyph.Rectangle(600, 0, 0, 100, 100));
        var font = FontTestSupport.Load(builder);

        Assert.Equal(512, font.Face.GetAdvanceWidth(FontSamples.NotdefGlyph));
        Assert.Equal(1024, font.Face.GetAdvanceWidth(FontSamples.BoxA));
        Assert.Equal(0, font.Face.GetAdvanceWidth(FontSamples.AcuteMark));
        Assert.Equal(600, font.Face.GetAdvanceWidth(13));
        Assert.Equal(600, font.Face.GetAdvanceWidth(14));
        Assert.Equal(600, font.Face.GetAdvanceWidth(15));
        Assert.Equal(0, font.Face.GetAdvanceWidth(16));
        Assert.Equal(0, font.Face.GetAdvanceWidth(-1));
    }

    [Theory]
    [InlineData((int)FontGlyfEncoding.Compact, false)]
    [InlineData((int)FontGlyfEncoding.Compact, true)]
    [InlineData((int)FontGlyfEncoding.Long, false)]
    [InlineData((int)FontGlyfEncoding.Long, true)]
    public void TheOutlinesOfSimpleGlyphsAreDecodedFromEveryEncoding(int encoding, bool longLoca)
    {
        var builder = FontSamples.Boxes();
        builder.GlyfEncoding = (FontGlyfEncoding)encoding;
        builder.UseLongLoca = longLoca;
        var font = FontTestSupport.Load(builder);

        // The geometry Common/FontSamples.cs describes, each contour closed by a line to its first point.
        Assert.Equal("M64,0L64,768L448,768L448,0L64,0ZM128,64L384,64L384,704L128,704L128,64Z", FontTestSupport.GetOutline(font, FontSamples.NotdefGlyph));
        Assert.Equal("", FontTestSupport.GetOutline(font, FontSamples.SpaceGlyph));
        Assert.Equal("M128,0L128,768L896,768L896,0L128,0Z", FontTestSupport.GetOutline(font, FontSamples.BoxA));
        Assert.Equal("M0,-192L0,832L768,832L768,-192L0,-192Z", FontTestSupport.GetOutline(font, FontSamples.BoxC));
        Assert.Equal("M0,0L256,768L512,0L0,0Z", FontTestSupport.GetOutline(font, FontSamples.TriangleD));
        Assert.Equal("M0,0L0,512L512,512L512,0L0,0ZM256,256L256,768L768,768L768,256L256,256Z", FontTestSupport.GetOutline(font, FontSamples.OverlapF));
        Assert.Equal("M-640,832L-640,960L-384,960L-384,832L-640,832Z", FontTestSupport.GetOutline(font, FontSamples.AcuteMark));

        // A glyph the font does not have has no outline.
        Assert.Equal("", FontTestSupport.GetOutline(font, 500));
        Assert.Equal("", FontTestSupport.GetOutline(font, -1));
    }

    [Fact]
    public void QuadraticContoursAreCompletedWithTheirImpliedPoints()
    {
        var font = FontTestSupport.Load(FontSamples.Curves());

        // No on-curve point: the contour starts half way between its last and its first control points, and each pair
        // of control points has an on-curve point half way between them.
        Assert.Equal("M768,256Q512,0 256,256Q0,512 256,768Q512,1024 768,768Q1024,512 768,256Z", FontTestSupport.GetOutline(font, 1));

        // The first point is a control point and the last one is on the curve: the contour starts at the last point.
        Assert.Equal("M256,0Q0,512 256,768L768,768Q1024,512 768,0L256,0Z", FontTestSupport.GetOutline(font, 2));

        // Two consecutive control points between two on-curve points.
        Assert.Equal("M0,0Q0,512 256,768Q512,1024 1024,1024L1024,0L0,0Z", FontTestSupport.GetOutline(font, 3));

        // A square and a round hole.
        Assert.Equal("M0,0L0,1024L1024,1024L1024,0L0,0ZM384,384Q512,256 640,384Q768,512 640,640Q512,768 384,640Q256,512 384,384Z", FontTestSupport.GetOutline(font, 4));
    }

    [Fact]
    public void TheOutlinesOfCffGlyphsAreDecodedFromTheirCharstrings()
    {
        var font = FontTestSupport.Load(FontSamples.Charstrings());

        // Computed by hand from the charstrings of Common/FontSamples.cs: every operator moves from the current point.
        Assert.Equal(11, font.GlyphCount);
        Assert.Equal("M100,0L100,700L400,700L400,0L100,0Z", FontTestSupport.GetOutline(font, 0));
        Assert.Equal("M50,0L150,0L150,200L50,200L50,0ZM50,300L50,400L150,400L150,300L50,300Z", FontTestSupport.GetOutline(font, 1));
        Assert.Equal("M0,0C0,100 100,200 200,200C300,200 400,100 400,0C400,-50 350,-100 300,-100L200,-100L100,-100C50,-100 0,-50 0,0Z", FontTestSupport.GetOutline(font, 2));
        Assert.Equal("M100,100C110,150 130,180 130,220C130,230 150,260 150,300C150,290 130,260 130,220C140,225 160,255 200,255C190,255 170,225 130,225L100,100Z", FontTestSupport.GetOutline(font, 3));
        Assert.Equal("M0,0C10,0 30,30 30,70C40,70 60,100 60,140C60,190 120,260 200,260C210,260 230,290 235,330C235,340 255,370 295,370C295,380 315,410 355,410C405,410 465,480 472,560L0,0Z", FontTestSupport.GetOutline(font, 4));
        Assert.Equal("M0,0C10,0 30,30 70,30C120,30 180,0 250,0C251,2 254,6 259,12C266,20 275,30 286,42C287,44 290,48 295,48C301,48 308,56 317,42C327,43 337,44 347,45C357,46 367,47 387,42C388,52 389,62 390,72C391,82 392,92 387,112L0,0Z", FontTestSupport.GetOutline(font, 5));
        Assert.Equal("M10,10L110,10L110,110L10,110L10,10Z", FontTestSupport.GetOutline(font, 6));
        Assert.Equal("M20,20L120,20L120,120L20,120L20,20Z", FontTestSupport.GetOutline(font, 7));
        Assert.Equal("M108,-108L1239,-1239L2371,-2371L2373,-2471L108,-108Z", FontTestSupport.GetOutline(font, 8));
        Assert.Equal("M15,15L25,15L25,25L15,15ZM115,15L125,25L115,15Z", FontTestSupport.GetOutline(font, 9));
        Assert.Equal("", FontTestSupport.GetOutline(font, 10));
        Assert.Equal("", FontTestSupport.GetOutline(font, 11));

        // The advances come from the horizontal metrics, never from the widths of the charstrings.
        Assert.Equal(500, font.Face.GetAdvanceWidth(0));
        Assert.Equal(400, font.Face.GetAdvanceWidth(6));
        Assert.Equal(FontOutlineKind.Cff, font.Face.Outlines);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void ACidKeyedFontDecodesEachGlyphWithItsFontDict(int selectorFormat)
    {
        var font = FontTestSupport.Load(FontSamples.CidKeyed(selectorFormat));

        // The subroutine 0 is a horizontal line for the glyphs 0 and 3, and a vertical line for the glyphs 1 and 2.
        Assert.Equal("M0,0L100,0L100,50L0,0Z", FontTestSupport.GetOutline(font, 0));
        Assert.Equal("M0,0L0,100L50,100L0,0Z", FontTestSupport.GetOutline(font, 1));
        Assert.Equal("M10,10L10,110L60,110L10,10Z", FontTestSupport.GetOutline(font, 2));
        Assert.Equal("M10,10L110,10L110,60L10,10Z", FontTestSupport.GetOutline(font, 3));
    }

    [Fact]
    public void TheArithmeticOperatorsOfACharstringAreEvaluated()
    {
        // Each expression leaves one value on the stack, which becomes the length of a horizontal line.
        (double Expected, Action<FontCharstring> Expression)[] cases =
        [
            (1, cs => cs.Escape(FontCharstring.And, 5, 3)),
            (0, cs => cs.Escape(FontCharstring.And, 5, 0)),
            (0, cs => cs.Escape(FontCharstring.Or, 0, 0)),
            (1, cs => cs.Escape(FontCharstring.Or, 0, 7)),
            (1, cs => cs.Escape(FontCharstring.Not, 0)),
            (0, cs => cs.Escape(FontCharstring.Not, 5)),
            (7, cs => cs.Escape(FontCharstring.Abs, -7)),
            (7, cs => cs.Escape(FontCharstring.Add, 3, 4)),
            (6, cs => cs.Escape(FontCharstring.Sub, 10, 4)),
            (4.5, cs => cs.Escape(FontCharstring.Div, 9, 2)),
            (-5, cs => cs.Escape(FontCharstring.Neg, 5)),
            (1, cs => cs.Escape(FontCharstring.Eq, 4, 4)),
            (0, cs => cs.Escape(FontCharstring.Eq, 4, 5)),
            (8, cs => cs.Escape(FontCharstring.Drop, 8, 9)),
            (42, cs => cs.Escape(FontCharstring.Put, 42, 3).Escape(FontCharstring.Get, 3)),
            (0, cs => cs.Escape(FontCharstring.Get, 31)),
            (10, cs => cs.Escape(FontCharstring.IfElse, 10, 20, 1, 2)),
            (10, cs => cs.Escape(FontCharstring.IfElse, 10, 20, 2, 2)),
            (20, cs => cs.Escape(FontCharstring.IfElse, 10, 20, 3, 2)),
            (1, cs => cs.Escape(FontCharstring.Random)),
            (42, cs => cs.Escape(FontCharstring.Mul, 6, 7)),
            (7, cs => cs.Escape(FontCharstring.Sqrt, 49)),
            (10, cs => cs.Escape(FontCharstring.Dup, 5).Escape(FontCharstring.Add)),
            (-6, cs => cs.Escape(FontCharstring.Exch, 10, 4).Escape(FontCharstring.Sub)),

            // 7 8 9 1 index gives 7 8 9 8: the value under the top. The three other values are then dropped.
            (8, cs => cs.Escape(FontCharstring.Index, 7, 8, 9, 1).Escape(FontCharstring.Exch).Escape(FontCharstring.Drop).Escape(FontCharstring.Exch).Escape(FontCharstring.Drop).Escape(FontCharstring.Exch).Escape(FontCharstring.Drop)),

            // A negative index is the top: 7 9 9, then 7 + (9 - 9).
            (7, cs => cs.Escape(FontCharstring.Index, 7, 9, -1).Escape(FontCharstring.Sub).Escape(FontCharstring.Add)),

            // 1 2 3 4, the top three rolled by one toward the top: 1 4 2 3, then 1 + 4 * (2 - 3).
            (-3, cs => cs.Escape(FontCharstring.Roll, 1, 2, 3, 4, 3, 1).Escape(FontCharstring.Sub).Escape(FontCharstring.Mul).Escape(FontCharstring.Add)),

            // Rolled the other way: 1 3 4 2, then 1 + 3 * (4 - 2). Four positions is no change: 1 + 2 * (3 - 4).
            (7, cs => cs.Escape(FontCharstring.Roll, 1, 2, 3, 4, 3, -1).Escape(FontCharstring.Sub).Escape(FontCharstring.Mul).Escape(FontCharstring.Add)),
            (-1, cs => cs.Escape(FontCharstring.Roll, 1, 2, 3, 4, 4, 4).Escape(FontCharstring.Sub).Escape(FontCharstring.Mul).Escape(FontCharstring.Add)),

            // Numbers with a fraction: HarfBuzz gives the same outline; FreeType rounds it.
            (0.5, cs => cs.Fixed(0.5)),
            (-100.25, cs => cs.Fixed(-100.25)),
        ];

        var cff = new FontCffWriter();
        foreach (var (_, expression) in cases)
        {
            var charstring = new FontCharstring().Op(FontCharstring.RMoveTo, 0, 0);
            expression(charstring);
            cff.CharStrings.Add(charstring.Op(FontCharstring.RLineTo, 0).Op(FontCharstring.RLineTo, 0, 10).Op(FontCharstring.EndChar).ToArray());
        }

        var font = LoadCff(cff);
        for (var i = 0; i < cases.Length; i++)
        {
            var x = cases[i].Expected.ToString("0.##", CultureInfo.InvariantCulture);
            Assert.Equal($"M0,0L{x},0L{x},10L0,0Z", FontTestSupport.GetOutline(font, i));
        }
    }

    [Fact]
    public void ACharstringEndsWhereItsBytesEnd()
    {
        // No endchar: the contour is closed all the same. A subroutine that ends without return goes back to its caller.
        var cff = new FontCffWriter();
        cff.LocalSubroutines[0].Add(new FontCharstring().Op(FontCharstring.RLineTo, 0, 10).ToArray());
        cff.CharStrings.Add(new FontCharstring().Op(FontCharstring.RMoveTo, 0, 0).Op(FontCharstring.RLineTo, 10, 0).Call(FontCharstring.CallSubr, 0, 1).Op(FontCharstring.RLineTo, -5, 0).ToArray());

        // A drawing operator without moveto starts at the origin, and the deprecated dotsection operator does nothing.
        cff.CharStrings.Add(new FontCharstring().Escape(0).Op(FontCharstring.RLineTo, 10, 0, 0, 10).Op(FontCharstring.EndChar).ToArray());

        // An empty charstring.
        cff.CharStrings.Add([]);
        var font = LoadCff(cff);

        Assert.Equal("M0,0L10,0L10,10L5,10L0,0Z", FontTestSupport.GetOutline(font, 0));
        Assert.Equal("M0,0L10,0L10,10L0,0Z", FontTestSupport.GetOutline(font, 1));
        Assert.Equal("", FontTestSupport.GetOutline(font, 2));
    }

    [Theory]
    [InlineData(FontCharstring.RLineTo)]
    [InlineData(6)] // hlineto
    [InlineData(7)] // vlineto
    [InlineData(FontCharstring.RRCurveTo)]
    [InlineData(24)] // rcurveline
    [InlineData(25)] // rlinecurve
    [InlineData(26)] // vvcurveto
    [InlineData(27)] // hhcurveto
    [InlineData(30)] // vhcurveto
    [InlineData(31)] // hvcurveto
    public void ALineOrCurveOperatorWithoutArgumentsDrawsNothing(int op)
    {
        var cff = new FontCffWriter();
        cff.CharStrings.Add(new FontCharstring().Op(FontCharstring.RMoveTo, 0, 0).Op(FontCharstring.RLineTo, 10, 0).Op(op).Op(FontCharstring.RLineTo, 0, 10).Op(FontCharstring.EndChar).ToArray());

        Assert.Equal("M0,0L10,0L10,10L0,0Z", FontTestSupport.GetOutline(LoadCff(cff), 0));
    }

    [Fact]
    public void AMalformedCharstringIsRejectedWhenItsGlyphIsDecoded()
    {
        (string Message, Action<FontCharstring> Charstring)[] cases =
        [
            ("too few arguments", cs => cs.Op(FontCharstring.RMoveTo, 0, 0).Op(FontCharstring.RLineTo, 1)),
            ("too few arguments", cs => cs.Op(FontCharstring.RMoveTo, 0)),
            ("too few arguments", cs => cs.Op(FontCharstring.RRCurveTo, 1, 2, 3, 4, 5)),
            ("too few arguments", cs => cs.Op(FontCharstring.CallSubr)),
            ("too few arguments", cs => cs.Escape(FontCharstring.Add, 1)),
            ("too few arguments", cs => cs.Escape(FontCharstring.Flex, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12)),
            ("subroutine that does not exist", cs => cs.Call(FontCharstring.CallSubr, 3, 2)),
            ("subroutine that does not exist", cs => cs.Call(FontCharstring.CallGSubr, 0, 0)),
            ("subroutine that does not exist", cs => cs.Fixed(-106.5).Op(FontCharstring.CallSubr)),
            ("nests more subroutine calls", cs => cs.Call(FontCharstring.CallSubr, 0, 2)),
            ("reserved operator 2", cs => cs.Op(2)),
            ("reserved operator 9", cs => cs.Op(9)),
            ("reserved operator 16", cs => cs.Op(16, 1)),
            ("reserved operator 12 1", cs => cs.Escape(1)),
            ("reserved operator 12 38", cs => cs.Escape(38)),
            ("divides by zero", cs => cs.Escape(FontCharstring.Div, 1, 0)),
            ("square root of a negative", cs => cs.Escape(FontCharstring.Sqrt, -1)),
            ("outside the transient array", cs => cs.Escape(FontCharstring.Put, 1, 32)),
            ("outside the transient array", cs => cs.Escape(FontCharstring.Get, -1)),
            ("below the stack", cs => cs.Escape(FontCharstring.Index, 1, 2, 2)),
            ("rolls more arguments", cs => cs.Escape(FontCharstring.Roll, 1, 2, 3, 1)),
            ("more arguments than the stack", cs => cs.Numbers([.. Enumerable.Repeat(1, 514)])),
            ("more arguments than the stack", cs => cs.Numbers([.. Enumerable.Repeat(1, 513)]).Escape(FontCharstring.Dup)),
            ("ends inside a hint mask", cs => cs.Op(FontCharstring.HStemHM, 1, 2).Op(FontCharstring.HintMask)),
            ("truncated", cs => cs.Raw(28, 1)),
            ("truncated", cs => cs.Raw(255, 1, 2, 3)),
            ("truncated", cs => cs.Raw(247)),
            ("truncated", cs => cs.Raw(12)),
            ("outside the coordinates", cs => cs.Op(FontCharstring.RMoveTo, 0, 0).Numbers(30000, 30000).Escape(FontCharstring.Mul).Op(FontCharstring.RLineTo, 0)),
            ("outside the coordinates", cs => cs.Op(FontCharstring.RMoveTo, 0, 0).Numbers(30000).Escape(FontCharstring.Dup).Escape(FontCharstring.Mul).Escape(FontCharstring.Dup).Escape(FontCharstring.Mul).Escape(FontCharstring.Dup).Escape(FontCharstring.Mul).Escape(FontCharstring.Dup).Escape(FontCharstring.Mul).Escape(FontCharstring.Dup).Escape(FontCharstring.Mul).Escape(FontCharstring.Dup).Escape(FontCharstring.Mul).Escape(FontCharstring.Dup).Escape(FontCharstring.Mul).Escape(FontCharstring.Dup).Escape(FontCharstring.Sub).Op(FontCharstring.RLineTo, 0)),
        ];

        var cff = new FontCffWriter();

        // Two local subroutines: one that calls itself, one that does nothing.
        cff.LocalSubroutines[0].Add(new FontCharstring().Call(FontCharstring.CallSubr, 0, 2).Op(FontCharstring.Return).ToArray());
        cff.LocalSubroutines[0].Add(new FontCharstring().Op(FontCharstring.Return).ToArray());
        foreach (var (_, build) in cases)
        {
            var charstring = new FontCharstring();
            build(charstring);
            cff.CharStrings.Add(charstring.ToArray());
        }

        // The font loads: a charstring is only read when its glyph is needed.
        var font = LoadCff(cff);
        for (var i = 0; i < cases.Length; i++)
        {
            var exception = Assert.Throws<InvalidImageContentException>(() => FontTestSupport.GetOutline(font, i));
            Assert.Contains(cases[i].Message, exception.Message);
            Assert.Equal(ImageFormat.Unknown, exception.Format);
        }
    }

    [Fact]
    public void TheFeaturesOfCffThatAreNotSupportedAreReported()
    {
        // An accented glyph made of two other glyphs by endchar, a form of Type 1 that the format deprecates.
        var cff = new FontCffWriter();
        cff.CharStrings.Add(new FontCharstring().Op(FontCharstring.EndChar, 0, 0, 65, 96).ToArray());
        var font = LoadCff(cff);
        var exception = Assert.Throws<UnsupportedImageFeatureException>(() => FontTestSupport.GetOutline(font, 0));
        Assert.Equal("Font: CFF seac", exception.Feature);
        Assert.Equal(ImageFormat.Unknown, exception.Format);

        // Type 1 charstrings in a CFF table.
        cff = new FontCffWriter { CharstringType = 1 };
        cff.CharStrings.Add(new FontCharstring().Op(FontCharstring.EndChar).ToArray());
        exception = Assert.Throws<UnsupportedImageFeatureException>(() => LoadCff(cff));
        Assert.Equal("Font: Type 1 charstrings", exception.Feature);

        // A CFF table is not a CFF2 table, whatever its tag says.
        var builder = FontSamples.Charstrings();
        builder.RawTables["CFF2"] = builder.RawTables["CFF "];
        builder.RawTables.Remove("CFF ");
        var invalid = Assert.Throws<InvalidImageContentException>(() => FontTestSupport.Load(builder));
        Assert.Contains("'CFF2' table has the unknown version 1", invalid.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheAccentedGlyphsOfCffAreGivenToTheCallersThatAcceptThem()
    {
        // The PDF renderer draws the base character and the accent of the deprecated form of endchar itself
        var cff = new FontCffWriter();
        cff.CharStrings.Add(new FontCharstring().Op(FontCharstring.RMoveTo, 0, 0).Op(FontCharstring.RLineTo, 10, 0, 0, 10).Op(FontCharstring.EndChar, 120, 180, 65, 194).ToArray());
        cff.CharStrings.Add(new FontCharstring().Op(FontCharstring.RMoveTo, 0, 0).Op(FontCharstring.RLineTo, 10, 0).Op(FontCharstring.EndChar).ToArray());
        var builder = new FontBuilder { CmapFormats = FontCmapFormats.Format4, UnitsPerEm = 1000 };
        builder.AddGlyph(FontGlyph.Empty(500));
        builder.AddGlyph(FontGlyph.Empty(500));
        cff.Apply(builder);
        var data = builder.RawTables["CFF "];
        var table = CffTable.Read(data);

        var sink = new FontTestSupport.SvgPathSink();
        var budget = new GlyphBudget(FontResourceLimits.Default);
        var accented = table.DecodeWithAccentedGlyphs(data, 0, sink, ref budget);
        Assert.Equal(new CffAccentedGlyph(120, 180, 65, 194, Width: null), accented);
        Assert.Equal("M0,0L10,0L10,10L0,0Z", sink.ToString());

        sink = new FontTestSupport.SvgPathSink();
        Assert.Null(table.DecodeWithAccentedGlyphs(data, 1, sink, ref budget));
        Assert.Equal("M0,0L10,0L0,0Z", sink.ToString());
    }

    [Fact]
    public void TheWorkOfACharstringIsLimited()
    {
        // One operation per operator and per segment: rmoveto, rlineto and its two lines, endchar.
        var cff = new FontCffWriter();
        cff.CharStrings.Add(new FontCharstring().Op(FontCharstring.RMoveTo, 0, 0).Op(FontCharstring.RLineTo, 10, 0, 0, 10).Op(FontCharstring.EndChar).ToArray());

        // Nine subroutines that each call the next one five times, the last one drawing lines: 5^9 lines, about two
        // million, from a font of a few hundred bytes.
        for (var i = 0; i < 9; i++)
        {
            var subroutine = new FontCharstring();
            for (var call = 0; call < 5; call++)
            {
                if (i == 8)
                {
                    subroutine.Op(FontCharstring.RLineTo, 1, 1);
                }
                else
                {
                    subroutine.Call(FontCharstring.CallSubr, i + 1, 9);
                }
            }

            cff.LocalSubroutines[0].Add(subroutine.Op(FontCharstring.Return).ToArray());
        }

        cff.CharStrings.Add(new FontCharstring().Op(FontCharstring.RMoveTo, 0, 0).Call(FontCharstring.CallSubr, 0, 9).Op(FontCharstring.EndChar).ToArray());

        static FontLoadOptions Options(long complexity) => new() { Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxGlyphComplexity = complexity } } };

        Assert.Equal("M0,0L10,0L10,10L0,0Z", FontTestSupport.GetOutline(LoadCff(cff, Options(5)), 0));
        var exception = Assert.Throws<ImageResourceLimitException>(() => FontTestSupport.GetOutline(LoadCff(cff, Options(4)), 0));
        Assert.Equal(ImageResourceLimitKind.GlyphComplexity, exception.Kind);
        Assert.Equal(4, exception.Limit);
        Assert.Equal(5, exception.Requested);

        var bomb = LoadCff(cff);
        Assert.HasCountLessThan(1024, bomb.Face.Data.RawBytes);
        exception = Assert.Throws<ImageResourceLimitException>(() => FontTestSupport.GetOutline(bomb, 1));
        Assert.Equal(ImageResourceLimitKind.GlyphComplexity, exception.Kind);
        Assert.Equal(ImageResourceLimits.DefaultMaxGlyphComplexity, exception.Limit);
    }

    [Fact]
    public void AMalformedCffTableIsRejectedWhenTheFontIsLoaded()
    {
        // The table of the sample: a header of 4 bytes, then the INDEX of the names (a count of 1, offsets of 1 byte).
        var valid = FontSamples.Charstrings().RawTables["CFF "];
        Assert.Equal(new byte[] { 1, 0, 4, 4, 0, 1, 1, 1 }, valid[..8]);

        static void AssertInvalid(byte[] table, string expectedMessage)
        {
            var builder = FontSamples.Charstrings();
            builder.RawTables["CFF "] = table;
            var exception = Assert.Throws<InvalidImageContentException>(() => FontTestSupport.Load(builder));
            Assert.Contains(expectedMessage, exception.Message);
            Assert.Equal(ImageFormat.Unknown, exception.Format);
        }

        byte[] Edit(Action<byte[]> edit)
        {
            var copy = (byte[])valid.Clone();
            edit(copy);
            return copy;
        }

        AssertInvalid(Edit(data => data[0] = 2), "unknown version 2");
        AssertInvalid(Edit(data => data[2] = 3), "header shorter");
        AssertInvalid(Edit(data => data[2] = 200), "invalid");
        AssertInvalid(Edit(data => data[6] = 0), "offsets of 0 bytes");
        AssertInvalid(Edit(data => data[6] = 5), "offsets of 5 bytes");
        AssertInvalid([1, 0, 4, 4, 0, 1, 1, 1, 250], "outside the table");
        AssertInvalid(Edit(data => data[5] = 200), "invalid");
        AssertInvalid([1, 0, 4, 4], "INDEX outside");

        // A table without font, with two fonts, and with a Top DICT that does not place the charstrings.
        byte[] empty = [0, 0];
        AssertInvalid([1, 0, 4, 4, .. empty, .. empty, .. empty, .. empty], "holds 0 fonts");
        AssertInvalid([1, 0, 4, 4, .. empty, 0, 2, 1, 1, 1, 1, .. empty, .. empty], "holds 2 fonts");
        AssertInvalid([1, 0, 4, 4, .. empty, 0, 1, 1, 1, 1, .. empty, .. empty], "does not say where its charstrings are");

        // Top DICTs: an offset that is negative, a real number where an offset is expected, operands without operator,
        // a reserved byte, a real number without end, a charstring INDEX that is empty.
        static byte[] WithTopDict(params byte[] dict) => [1, 0, 4, 4, 0, 0, 0, 1, 1, 1, (byte)(dict.Length + 1), .. dict, 0, 0, 0, 0];
        AssertInvalid(WithTopDict(138, 17), "not a position of the table");
        AssertInvalid(WithTopDict(30, 0x1A, 0x5F, 17), "not a position of the table");
        AssertInvalid(WithTopDict(139, 139), "operands without operator");
        AssertInvalid(WithTopDict(22, 17), "reserved byte 22");
        AssertInvalid(WithTopDict(30, 0x12, 0x34), "truncated");
        AssertInvalid(WithTopDict(30, 0xDD, 0xFF, 17), "malformed real number");
        AssertInvalid(WithTopDict([.. Enumerable.Repeat((byte)139, 49), 17]), "too many operands");
        AssertInvalid(WithTopDict(139 + 13, 17), "no charstring");

        // A CID-keyed font without its font DICTs, and one whose selector has an unknown format.
        AssertInvalid(WithTopDict(139, 139, 139, 12, 30, 139 + 13, 17), "INDEX");
        var cid = FontSamples.CidKeyed(0);
        var table = cid.RawTables["CFF "];
        Assert.Equal(new byte[] { 0, 0, 1, 1, 0 }, table[^5..]);
        table[^5] = 7;
        var cidException = Assert.Throws<InvalidImageContentException>(() => FontTestSupport.Load(cid));
        Assert.Contains("selector of the unknown format 7", cidException.Message);

        // A glyph whose font DICT does not exist is found when the glyph is decoded.
        foreach (var format in (int[])[0, 3])
        {
            var builder = FontSamples.CidKeyed(format);
            table = builder.RawTables["CFF "];
            if (format == 0)
            {
                table[^3] = 9;
            }
            else
            {
                // The ranges end with the font DICT of the last one and the number of glyphs.
                Assert.Equal(new byte[] { 0, 0, 4 }, table[^3..]);
                table[^3] = 9;
            }

            var font = FontTestSupport.Load(builder);
            Assert.Equal("M0,0L100,0L100,50L0,0Z", FontTestSupport.GetOutline(font, 0));
            var glyph = format == 0 ? 1 : 3;
            cidException = Assert.Throws<InvalidImageContentException>(() => FontTestSupport.GetOutline(font, glyph));
            Assert.Contains("font DICT that does not exist", cidException.Message);
        }
    }

    [Fact]
    public void EveryTruncationOfACffFontIsRejectedOrGivesAUsableFont()
    {
        foreach (var data in (byte[][])[FontSamples.Charstrings().Build(), FontSamples.CidKeyed().Build()])
        {
            for (var length = 0; length < data.Length; length++)
            {
                try
                {
                    var font = Font.Load(data.AsSpan(0, length));
                    for (var glyph = 0; glyph < font.GlyphCount; glyph++)
                    {
                        try
                        {
                            FontTestSupport.GetOutline(font, glyph);
                        }
                        catch (InvalidImageContentException)
                        {
                        }
                    }
                }
                catch (Exception exception) when (exception is InvalidImageContentException or UnknownImageFormatException)
                {
                }
            }
        }
    }

    /// <summary>Loads a font whose glyphs are the charstrings of a CFF table.</summary>
    private static Font LoadCff(FontCffWriter cff, FontLoadOptions? options = null)
    {
        var builder = new FontBuilder { CmapFormats = FontCmapFormats.Format4, UnitsPerEm = 1000 };
        for (var i = 0; i < cff.CharStrings.Count; i++)
        {
            builder.AddGlyph(FontGlyph.Empty(500));
        }

        cff.Apply(builder);
        return FontTestSupport.Load(builder, options);
    }

    [Fact]
    public void DegenerateContoursAreKeptAsTheyAre()
    {
        var builder = new FontBuilder { CmapFormats = FontCmapFormats.Format4 };
        builder.AddGlyph(FontGlyph.Empty(500));
        builder.AddGlyph(FontGlyph.Polygons(500, [(0, 0), (0, 100), (100, 100), (0, 0)]), 'a');
        builder.AddGlyph(FontGlyph.Polygons(500, [(0, 0), (0, 0), (100, 100), (100, 100)]), 'b');
        var glyph = new FontGlyph { AdvanceWidth = 500 };
        glyph.Contours.Add([new FontPoint(0, 0), new FontPoint(50, 100, false), new FontPoint(0, 0)]);
        glyph.Contours.Add([new FontPoint(7, 7, false)]);
        glyph.Contours.Add([new FontPoint(7, 7, false), new FontPoint(9, 9, false)]);
        glyph.Contours.Add([new FontPoint(1, 1), new FontPoint(2, 2)]);
        glyph.Contours.Add([new FontPoint(5, 6)]);
        builder.AddGlyph(glyph, 'c');
        var font = FontTestSupport.Load(builder);

        // What hb-vector 14.6.0 prints for this font, with its own reader and with FreeType: repeated points are kept,
        // and the line that closes a contour is always there.
        Assert.Equal("M0,0L0,100L100,100L0,0L0,0Z", FontTestSupport.GetOutline(font, 1));
        Assert.Equal("M0,0L0,0L100,100L100,100L0,0Z", FontTestSupport.GetOutline(font, 2));
        Assert.Equal("M0,0Q50,100 0,0L0,0ZM7,7Q7,7 7,7ZM8,8Q7,7 8,8Q9,9 8,8ZM1,1L2,2L1,1ZM5,6L5,6Z", FontTestSupport.GetOutline(font, 3));
    }

    [Fact]
    public void CompositeGlyphsPlaceAndTransformTheirComponents()
    {
        var font = FontTestSupport.Load(FontSamples.Boxes());

        // A, then the mark moved by (1152, 0).
        Assert.Equal("M128,0L128,768L896,768L896,0L128,0ZM512,832L512,960L768,960L768,832L512,832Z", FontTestSupport.GetOutline(font, FontSamples.CompositeAacute));

        // B, (64, 0)-(448, 512), scaled by 1.5 then moved by (64, 0).
        Assert.Equal("M160,0L160,768L736,768L736,0L160,0Z", FontTestSupport.GetOutline(font, FontSamples.ScaledH));
    }

    [Fact]
    public void ACompositeGlyphAppliesEveryFormOfTransformation()
    {
        var builder = new FontBuilder { CmapFormats = FontCmapFormats.Format4 };
        builder.AddGlyph(FontGlyph.Empty(500));
        var square = builder.AddGlyph(FontGlyph.Rectangle(500, 0, 0, 100, 200), 'a');

        // Different scales on the two axes.
        var stretched = builder.AddGlyph(FontGlyph.Composite(500, new FontComponent { GlyphId = square, XScale = 0.5, YScale = 1.5, Argument1 = 10, Argument2 = 20 }));

        // A quarter turn: x' = -y, y' = x.
        var turned = builder.AddGlyph(FontGlyph.Composite(500, new FontComponent { GlyphId = square, XScale = 0, YScale = 0, Scale01 = 1, Scale10 = -1 }));

        // The offset is transformed with the component when the font asks for it, and never otherwise.
        var scaledOffset = builder.AddGlyph(FontGlyph.Composite(500, new FontComponent { GlyphId = square, XScale = 0.5, YScale = 0.5, Argument1 = 100, Argument2 = 40, ScaledComponentOffset = true }));
        var unscaledOffset = builder.AddGlyph(FontGlyph.Composite(500, new FontComponent { GlyphId = square, XScale = 0.5, YScale = 0.5, Argument1 = 100, Argument2 = 40, UnscaledComponentOffset = true }));

        // Offsets that need 16 bits, and a composite of composites.
        var far = builder.AddGlyph(FontGlyph.Composite(500, new FontComponent { GlyphId = square, Argument1 = 1000, Argument2 = -300 }));
        var nested = builder.AddGlyph(FontGlyph.Composite(500, new FontComponent { GlyphId = stretched, Argument1 = 1, Argument2 = 2 }, new FontComponent { GlyphId = far, XScale = 0.5, YScale = 0.5 }));
        var font = FontTestSupport.Load(builder);

        Assert.Equal("M10,20L10,320L60,320L60,20L10,20Z", FontTestSupport.GetOutline(font, stretched));
        Assert.Equal("M0,0L-200,0L-200,100L0,100L0,0Z", FontTestSupport.GetOutline(font, turned));
        Assert.Equal("M50,20L50,120L100,120L100,20L50,20Z", FontTestSupport.GetOutline(font, scaledOffset));
        Assert.Equal("M100,40L100,140L150,140L150,40L100,40Z", FontTestSupport.GetOutline(font, unscaledOffset));
        Assert.Equal("M1000,-300L1000,-100L1100,-100L1100,-300L1000,-300Z", FontTestSupport.GetOutline(font, far));
        Assert.Equal("M11,22L11,322L61,322L61,22L11,22ZM500,-150L500,-50L550,-50L550,-150L500,-150Z", FontTestSupport.GetOutline(font, nested));
    }

    [Fact]
    public void ACompositeGlyphCanPlaceAComponentByMatchingPoints()
    {
        var builder = new FontBuilder { CmapFormats = FontCmapFormats.Format4 };
        builder.AddGlyph(FontGlyph.Empty(500));
        var square = builder.AddGlyph(FontGlyph.Rectangle(500, 0, 0, 100, 100), 'a');
        var small = builder.AddGlyph(FontGlyph.Rectangle(500, 10, 10, 30, 30), 'b');

        // The point 0 of the small square, (10, 10), is moved onto the point 2 of the large one, (100, 100).
        var matched = FontGlyph.Composite(
            500,
            new FontComponent { GlyphId = square },
            new FontComponent { GlyphId = small, MatchesPoints = true, Argument1 = 2, Argument2 = 0 });
        matched.BoundsOverride = new FontBounds(0, 0, 120, 120);
        var glyph = builder.AddGlyph(matched);
        var font = FontTestSupport.Load(builder);

        Assert.Equal("M0,0L0,100L100,100L100,0L0,0ZM100,100L100,120L120,120L120,100L100,100Z", FontTestSupport.GetOutline(font, glyph));

        // A point that does not exist is an error of the font.
        var invalid = FontGlyph.Composite(
            500,
            new FontComponent { GlyphId = square },
            new FontComponent { GlyphId = small, MatchesPoints = true, Argument1 = 4, Argument2 = 0 });
        invalid.BoundsOverride = new FontBounds(0, 0, 120, 120);
        var invalidGlyph = builder.AddGlyph(invalid);
        var invalidFont = FontTestSupport.Load(builder);
        Assert.Throws<InvalidImageContentException>(() => FontTestSupport.GetOutline(invalidFont, invalidGlyph));
    }

    [Fact]
    public void ACompositeGlyphThatRefersToItselfIsRejected()
    {
        var builder = new FontBuilder { CmapFormats = FontCmapFormats.Format4 };
        builder.AddGlyph(FontGlyph.Empty(500));
        var loop = FontGlyph.Composite(500, new FontComponent { GlyphId = 1, Argument1 = 1 });
        loop.BoundsOverride = new FontBounds(0, 0, 10, 10);
        builder.AddGlyph(loop, 'a');
        var font = FontTestSupport.Load(builder);

        var exception = Assert.Throws<InvalidImageContentException>(() => FontTestSupport.GetOutline(font, 1));
        Assert.Equal(ImageFormat.Unknown, exception.Format);

        // A component that is not a glyph of the font.
        var missing = FontGlyph.Composite(500, new FontComponent { GlyphId = 7 });
        missing.BoundsOverride = new FontBounds(0, 0, 10, 10);
        builder.Glyphs[1] = missing;
        var fontWithMissingComponent = FontTestSupport.Load(builder);
        Assert.Throws<InvalidImageContentException>(() => FontTestSupport.GetOutline(fontWithMissingComponent, 1));
    }

    [Fact]
    public void TheComplexityOfAGlyphIsLimited()
    {
        // A square is 4 points; a composite of two squares is 2 components, 8 points, and the 4 points of the second
        // square moved by its offset.
        var builder = new FontBuilder { CmapFormats = FontCmapFormats.Format4 };
        builder.AddGlyph(FontGlyph.Empty(500));
        var square = builder.AddGlyph(FontGlyph.Rectangle(500, 0, 0, 100, 100), 'a');
        var pair = builder.AddGlyph(FontGlyph.Composite(500, new FontComponent { GlyphId = square }, new FontComponent { GlyphId = square, Argument1 = 100 }));

        static Font Load(FontBuilder builder, long complexity)
            => FontTestSupport.Load(builder, new FontLoadOptions { Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxGlyphComplexity = complexity } } });

        Assert.Equal("M0,0L0,100L100,100L100,0L0,0Z", FontTestSupport.GetOutline(Load(builder, 4), square));
        var exception = Assert.Throws<ImageResourceLimitException>(() => FontTestSupport.GetOutline(Load(builder, 3), square));
        Assert.Equal(ImageResourceLimitKind.GlyphComplexity, exception.Kind);
        Assert.Equal(3, exception.Limit);
        Assert.Equal(4, exception.Requested);

        Assert.NotEmpty(FontTestSupport.GetOutline(Load(builder, 14), pair));
        Assert.Equal(ImageResourceLimitKind.GlyphComplexity, Assert.Throws<ImageResourceLimitException>(() => FontTestSupport.GetOutline(Load(builder, 13), pair)).Kind);

        // A component nested in another one is moved, and charged, at each level: 4 points, moved by their scale
        // and their offset at the inner level, and by their offset at the outer one.
        var nested = new FontBuilder { CmapFormats = FontCmapFormats.Format4 };
        nested.AddGlyph(FontGlyph.Empty(500));
        var inner = nested.AddGlyph(FontGlyph.Rectangle(500, 0, 0, 100, 100), 'a');
        var middle = nested.AddGlyph(FontGlyph.Composite(500, new FontComponent { GlyphId = inner, Argument1 = 10, XScale = 1.5 }));
        var outer = nested.AddGlyph(FontGlyph.Composite(500, new FontComponent { GlyphId = middle, Argument2 = 10 }));
        Assert.Equal("M10,10L10,110L160,110L160,10L10,10Z", FontTestSupport.GetOutline(Load(nested, 18), outer));
        Assert.Equal(ImageResourceLimitKind.GlyphComplexity, Assert.Throws<ImageResourceLimitException>(() => FontTestSupport.GetOutline(Load(nested, 17), outer)).Kind);

        // Glyphs that double at each level: 2^20 squares from 21 small glyphs. The limit stops the expansion.
        var doubling = new FontBuilder { CmapFormats = FontCmapFormats.Format4 };
        doubling.AddGlyph(FontGlyph.Empty(500));
        var previous = doubling.AddGlyph(FontGlyph.Rectangle(500, 0, 0, 10, 10), 'a');
        for (var level = 0; level < 20; level++)
        {
            var composite = FontGlyph.Composite(500, new FontComponent { GlyphId = previous }, new FontComponent { GlyphId = previous, Argument1 = 1 });
            composite.BoundsOverride = new FontBounds(0, 0, 30, 10);
            previous = doubling.AddGlyph(composite);
        }

        var bomb = FontTestSupport.Load(doubling);
        Assert.HasCountLessThan(2048, doubling.Build());
        Assert.Equal(ImageResourceLimitKind.GlyphComplexity, Assert.Throws<ImageResourceLimitException>(() => FontTestSupport.GetOutline(bomb, previous)).Kind);
    }

    [Fact]
    public void TheBytesOfAFontAreLimited()
    {
        var data = FontSamples.Boxes().Build();
        static FontLoadOptions Options(ImageResourceLimits limits) => new() { Configuration = new ImageConfiguration { Limits = limits } };

        // The bytes read, at the limit and one under.
        Assert.Equal(13, Font.Load(data, Options(new ImageResourceLimits { MaxEncodedBytes = data.Length })).GlyphCount);
        var exception = Assert.Throws<ImageResourceLimitException>(() => Font.Load(data, Options(new ImageResourceLimits { MaxEncodedBytes = data.Length - 1 })));
        Assert.Equal(ImageResourceLimitKind.EncodedBytes, exception.Kind);
        Assert.Equal(data.Length - 1, exception.Limit);

        using (var stream = new MemoryStream(data))
        {
            Assert.Equal(13, Font.Load(stream, Options(new ImageResourceLimits { MaxEncodedBytes = data.Length })).GlyphCount);
        }

        using (var stream = new MemoryStream(data))
        {
            Assert.Equal(ImageResourceLimitKind.EncodedBytes, Assert.Throws<ImageResourceLimitException>(() => Font.Load(stream, Options(new ImageResourceLimits { MaxEncodedBytes = data.Length - 1 }))).Kind);
        }

        using (var stream = CreateNonSeekableStream(data))
        {
            Assert.Equal(13, Font.Load(stream, Options(new ImageResourceLimits { MaxEncodedBytes = data.Length })).GlyphCount);
        }

        using (var stream = CreateNonSeekableStream(data))
        {
            Assert.Equal(ImageResourceLimitKind.EncodedBytes, Assert.Throws<ImageResourceLimitException>(() => Font.Load(stream, Options(new ImageResourceLimits { MaxEncodedBytes = data.Length - 1 }))).Kind);
        }

        // The bytes the font keeps.
        Assert.Equal(13, Font.Load(data, Options(new ImageResourceLimits { MaxFontBytes = data.Length })).GlyphCount);
        exception = Assert.Throws<ImageResourceLimitException>(() => Font.Load(data, Options(new ImageResourceLimits { MaxFontBytes = data.Length - 1 })));
        Assert.Equal(ImageResourceLimitKind.FontBytes, exception.Kind);
        Assert.Equal(data.Length - 1, exception.Limit);
        Assert.Equal(data.Length, exception.Requested);
        using (var stream = CreateNonSeekableStream(data))
        {
            Assert.Equal(ImageResourceLimitKind.FontBytes, Assert.Throws<ImageResourceLimitException>(() => Font.Load(stream, Options(new ImageResourceLimits { MaxFontBytes = data.Length - 1 }))).Kind);
        }
    }

    [Fact]
    public async Task AFontIsLoadedFromAPathAStreamOrASpan()
    {
        var data = FontSamples.Boxes().Build();
        var directory = Path.Combine(Path.GetTempPath(), "font-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "boxes.ttf");
            await File.WriteAllBytesAsync(path, data, TestContext.Current.CancellationToken);

            Assert.Equal("Meziantou Boxes", Font.Load(path).FamilyName);
            Assert.Equal("Meziantou Boxes", (await Font.LoadAsync(path, cancellationToken: TestContext.Current.CancellationToken)).FamilyName);
            Assert.Single(FontCollection.Load(path));
            Assert.Single(await FontCollection.LoadAsync(path, cancellationToken: TestContext.Current.CancellationToken));

            // A stream is read from its position and left open.
            using var stream = new MemoryStream([1, 2, 3, .. data]);
            stream.Position = 3;
            Assert.Equal("Meziantou Boxes", Font.Load(stream).FamilyName);
            stream.Position = 3;
            Assert.Equal("Meziantou Boxes", (await Font.LoadAsync(stream, cancellationToken: TestContext.Current.CancellationToken)).FamilyName);
            stream.Position = 3;
            Assert.Single(FontCollection.Load(stream));
            stream.Position = 3;
            Assert.Single(await FontCollection.LoadAsync(stream, cancellationToken: TestContext.Current.CancellationToken));
            Assert.True(stream.CanRead);

            using var forwardOnly = CreateNonSeekableStream(data);
            Assert.Equal("Meziantou Boxes", (await Font.LoadAsync(forwardOnly, cancellationToken: TestContext.Current.CancellationToken)).FamilyName);

            // The span is copied: changing it afterwards does not change the font.
            var copy = (byte[])data.Clone();
            var font = Font.Load(copy);
            Array.Clear(copy);
            Assert.Equal("Meziantou Boxes", font.FamilyName);
            Assert.Equal("M128,0L128,768L896,768L896,0L128,0Z", FontTestSupport.GetOutline(font, FontSamples.BoxA));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task LoadingValidatesItsArguments()
    {
        Assert.Throws<ArgumentNullException>("path", () => Font.Load((string)null!));
        Assert.Throws<ArgumentException>("path", () => Font.Load(""));
        Assert.Throws<ArgumentNullException>("stream", () => Font.Load((Stream)null!));
        Assert.Throws<ArgumentNullException>("path", () => FontCollection.Load((string)null!));
        Assert.Throws<ArgumentException>("path", () => FontCollection.Load(""));
        Assert.Throws<ArgumentNullException>("stream", () => FontCollection.Load((Stream)null!));
        Assert.Throws<ArgumentNullException>("path", () => { _ = Font.LoadAsync((string)null!, cancellationToken: TestContext.Current.CancellationToken); });
        Assert.Throws<ArgumentNullException>("stream", () => { _ = Font.LoadAsync((Stream)null!, cancellationToken: TestContext.Current.CancellationToken); });
        Assert.Throws<ArgumentNullException>("path", () => { _ = FontCollection.LoadAsync((string)null!, cancellationToken: TestContext.Current.CancellationToken); });
        Assert.Throws<ArgumentNullException>("stream", () => { _ = FontCollection.LoadAsync((Stream)null!, cancellationToken: TestContext.Current.CancellationToken); });
        Assert.Throws<ArgumentNullException>(() => new FontLoadOptions { Configuration = null! });
        Assert.Same(ImageConfiguration.Default, FontLoadOptions.Default.Configuration);

        using var closed = new MemoryStream();
        closed.Dispose();
        Assert.Throws<ArgumentException>("stream", () => Font.Load(closed));
        Assert.Throws<ArgumentException>("stream", () => FontCollection.Load(closed));

        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();
        using var stream = new MemoryStream(FontSamples.Boxes().Build());
        await Assert.ThrowsAsync<OperationCanceledException>(() => Font.LoadAsync(stream, cancellationToken: canceled.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => FontCollection.LoadAsync("missing.ttf", cancellationToken: canceled.Token));
        Assert.Throws<FileNotFoundException>(() => Font.Load(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".ttf")));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void AFontCollectionGivesEveryFace(int version)
    {
        var data = FontBuilder.WriteCollection([FontSamples.Boxes().BuildTables(), FontSamples.Curves().BuildTables()], version);

        var collection = FontCollection.Load(data);

        Assert.HasCount(2, collection);
        Assert.Equal("Meziantou Boxes", collection[0].FamilyName);
        Assert.Equal("Meziantou Curves", collection[1].FamilyName);
        Assert.Equal(new[] { "Meziantou Boxes", "Meziantou Curves" }, collection.Select(font => font.FamilyName).ToArray());
        Assert.Equal("M128,0L128,768L896,768L896,0L128,0Z", FontTestSupport.GetOutline(collection[0], FontSamples.BoxA));
        Assert.Equal("M768,256Q512,0 256,256Q0,512 256,768Q512,1024 768,768Q1024,512 768,256Z", FontTestSupport.GetOutline(collection[1], 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => collection[2]);
        Assert.Throws<ArgumentOutOfRangeException>(() => collection[-1]);

        // Loading a collection as a font gives its first face.
        Assert.Equal("Meziantou Boxes", Font.Load(data).FamilyName);
    }

    [Fact]
    public void TheFacesOfAFontCollectionAreLimited()
    {
        var boxes = FontSamples.Boxes().BuildTables();
        static FontLoadOptions Options(int maxFaces) => new() { Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxFontCollectionFaces = maxFaces } } };

        // 1,024 faces by default; one more is rejected before any face is read.
        Assert.HasCount(1024, FontCollection.Load(FontBuilder.WriteCollection(Enumerable.Repeat(boxes, 1024).ToArray())));
        var exception = Assert.Throws<ImageResourceLimitException>(() => FontCollection.Load(FontBuilder.WriteCollection(Enumerable.Repeat(boxes, 1025).ToArray())));
        Assert.Equal(ImageResourceLimitKind.FontCollectionFaces, exception.Kind);
        Assert.Equal(1024, exception.Limit);
        Assert.Equal(1025, exception.Requested);

        // The limit is configurable.
        var data = FontBuilder.WriteCollection([boxes, FontSamples.Curves().BuildTables()]);
        Assert.HasCount(2, FontCollection.Load(data, Options(2)));
        exception = Assert.Throws<ImageResourceLimitException>(() => FontCollection.Load(data, Options(1)));
        Assert.Equal(ImageResourceLimitKind.FontCollectionFaces, exception.Kind);
        Assert.Equal(1, exception.Limit);

        // A count larger than the file is rejected without allocating the faces.
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(8), int.MaxValue);
        exception = Assert.Throws<ImageResourceLimitException>(() => FontCollection.Load(data));
        Assert.Equal(ImageResourceLimitKind.FontCollectionFaces, exception.Kind);
        Assert.Equal(int.MaxValue, exception.Requested);

        // The font code reports the limit with its own kind.
        var limits = new Fonts.FontResourceLimits { MaxCollectionFaces = 1 };
        var fontException = Assert.Throws<Fonts.FontResourceLimitException>(() => Fonts.FontLoader.Load(FontBuilder.WriteCollection([boxes, boxes]), new Fonts.PooledFontEnvironment(limits, 64 * 1024 * 1024)));
        Assert.Equal(Fonts.FontResourceLimitKind.CollectionFaces, fontException.Kind);
        Assert.Equal(1, fontException.Limit);
        Assert.Equal(2, fontException.Requested);
    }

    [Fact]
    public void TheFacesOfAFontCollectionAtTheSameOffsetAreReadOnce()
    {
        var data = FontBuilder.WriteCollection([FontSamples.Boxes().BuildTables(), FontSamples.Curves().BuildTables(), FontSamples.Boxes().BuildTables()]);
        data.AsSpan(12, 4).CopyTo(data.AsSpan(20));

        var faces = Fonts.FontLoader.Load(data, new Fonts.PooledFontEnvironment(Fonts.FontResourceLimits.Default, 64 * 1024 * 1024));

        Assert.HasCount(3, faces);
        Assert.Same(faces[0], faces[2]);
        Assert.NotSame(faces[0], faces[1]);
        Assert.Equal("Meziantou Curves", FontCollection.Load(data)[1].FamilyName);
    }

    [Fact]
    public void TheFacesOfAFontCollectionShareWhatTheirTablesDescribe()
    {
        // Two faces with the same tables but their names, and a third one that also has another number of glyphs
        var environment = new PooledFontEnvironment(FontResourceLimits.Default, 64 * 1024 * 1024);
        var regular = CreateFace("Regular");
        var other = CreateFace("Other");
        var small = FontSamples.Boxes();
        small.Glyphs.RemoveRange(3, small.Glyphs.Count - 3);
        foreach (var key in small.CharacterMap.Where(entry => entry.Value >= 3).Select(entry => entry.Key).ToArray())
        {
            small.CharacterMap.Remove(key);
        }

        small.KerningPairs.Clear();
        var smallTables = small.BuildTables();
        smallTables["cmap"] = regular.BuildTables()["cmap"];

        var data = FontBuilder.WriteCollection([regular.BuildTables(), other.BuildTables(), smallTables]);
        var faces = FontLoader.Load(data, environment);

        Assert.True(faces[0].NamedInstances.Length == 2 && faces[0].NamedInstances == faces[1].NamedInstances);
        Assert.True(faces[0].Axes == faces[1].Axes);
        Assert.Equal(["Regular", "Other", "Regular"], faces.Select(face => face.SubfamilyName).ToArray());

        // Each face is the one of a font with the same tables
        AssertSameFont(FontTestSupport.Load(regular), FontCollection.Load(data)[0], sameGlyphBytes: true);
        AssertSameFont(FontTestSupport.Load(other), FontCollection.Load(data)[1], sameGlyphBytes: true);
        Assert.Equal(FontSamples.FrameE, faces[0].MapCodePoint('E'));
        Assert.Equal(FontSamples.BoxA, faces[2].MapCodePoint('A'));
        Assert.Equal(0, faces[2].MapCodePoint('E'));
        Assert.True(faces[2].NamedInstances.IsEmpty);

        static FontBuilder CreateFace(string subfamily)
        {
            var builder = FontSamples.Boxes();
            builder.SubfamilyName = subfamily;
            builder.Axes.Add(new FontAxisDefinition("wght", 100, 400, 900, "Weight"));
            builder.NamedInstances.Add(new FontNamedInstanceDefinition("Light", [300]));
            builder.NamedInstances.Add(new FontNamedInstanceDefinition("Bold", [700]));
            return builder;
        }
    }

    [Fact]
    public void TheTablesTheFacesOfAFontCollectionReadAreBoundedByItsLength()
    {
        var environment = new PooledFontEnvironment(FontResourceLimits.Default, 64 * 1024 * 1024);

        // 1,024 directories of the same tables
        var shared = FontLoader.Load(WriteOverlappingCollection(1024, sharedDirectory: false, nameStep: 0), environment);
        Assert.HasCount(1024, shared.Distinct(ReferenceEqualityComparer.Instance));
        Assert.All(shared, face => Assert.Same(shared[0].FamilyName, face.FamilyName));

        // Name tables that overlap: 4 of them are read, 64 of them would read 30 MiB of a file of 1 MiB
        Assert.HasCount(4, FontLoader.Load(WriteOverlappingCollection(4, sharedDirectory: false, nameStep: 16 * 1024), environment));
        var data = WriteOverlappingCollection(64, sharedDirectory: false, nameStep: 16 * 1024);
        var exception = Assert.Throws<FontResourceLimitException>(() => FontLoader.Load(data, environment));
        Assert.Equal(FontResourceLimitKind.FontBytes, exception.Kind);
        Assert.True(exception.Limit >= 2L * data.Length && exception.Limit < 3L * data.Length);
    }

    [Fact]
    public void DataThatIsNotAFontIsNotRecognized()
    {
        Assert.Throws<UnknownImageFormatException>(() => Font.Load([]));
        Assert.Throws<UnknownImageFormatException>(() => Font.Load([0, 1, 0]));
        Assert.Throws<UnknownImageFormatException>(() => Font.Load("not a font at all"u8));
        Assert.Throws<UnknownImageFormatException>(() => FontCollection.Load([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]));

        // A PostScript Type 1 font in an sfnt wrapper is recognized, and not supported.
        var exception = Assert.Throws<UnsupportedImageFeatureException>(() => Font.Load("typ1\0\0\0\0\0\0\0\0"u8));
        Assert.Equal(ImageFormat.Unknown, exception.Format);
        Assert.StartsWith("Font: ", exception.Feature);
    }

    [Theory]
    [InlineData("head")]
    [InlineData("hhea")]
    [InlineData("maxp")]
    [InlineData("hmtx")]
    [InlineData("cmap")]
    [InlineData("loca")]
    public void AFontWithoutARequiredTableIsInvalid(string tag)
    {
        var builder = FontSamples.Boxes();
        builder.OmittedTables.Add(tag);

        var exception = Assert.Throws<InvalidImageContentException>(() => FontTestSupport.Load(builder));
        Assert.Contains("'" + tag + "'", exception.Message);
        Assert.Equal(ImageFormat.Unknown, exception.Format);
    }

    [Fact]
    public void AFontWithoutOutlineTableHasEmptyGlyphs()
    {
        var builder = FontSamples.Boxes();
        builder.OmittedTables.Add("glyf");
        builder.OmittedTables.Add("loca");
        var font = FontTestSupport.Load(builder);

        Assert.Equal(13, font.GlyphCount);
        Assert.Equal(1024, font.Face.GetAdvanceWidth(FontSamples.BoxA));
        Assert.Equal("", FontTestSupport.GetOutline(font, FontSamples.BoxA));
    }

    [Fact]
    public void EveryTruncationOfAFontIsRejectedOrGivesAUsableFont()
    {
        // A font is a graph of offsets: a prefix can still hold every table a use needs. Whatever the prefix, loading
        // and reading every glyph throw nothing else than the documented exceptions.
        var data = FontSamples.Boxes().Build();
        var rejected = 0;
        for (var length = 0; length < data.Length; length++)
        {
            try
            {
                var font = Font.Load(data.AsSpan(0, length));
                for (var glyph = 0; glyph < font.GlyphCount; glyph++)
                {
                    FontTestSupport.GetOutline(font, glyph);
                    font.Face.GetAdvanceWidth(glyph);
                }

                for (var codePoint = 0; codePoint < 0x3000; codePoint++)
                {
                    font.Face.MapCodePoint(codePoint);
                }
            }
            catch (Exception exception) when (exception is InvalidImageContentException or UnknownImageFormatException)
            {
                rejected++;
            }
        }

        // The tables are written in the order of their tags, and the last one, post, is optional beyond its header.
        Assert.True(rejected > data.Length - 64, $"Only {rejected} of {data.Length} prefixes were rejected");
    }

    [Fact]
    public void AnOptionalTableThatIsTruncatedIsLeftOut()
    {
        // Whatever the length of an optional table, the font loads and its glyphs have their outlines.
        var variable = FontSamples.Variable();
        AssertUsable(variable, FontSamples.VariableA, variable.BuildTables(), ["fvar", "gvar", "HVAR", "name", "post", "OS/2"]);
        var color = FontSamples.ColorBoxes();
        AssertUsable(color, FontSamples.BoxA, color.BuildTables(), ["COLR", "CPAL", "name"]);
        var positioned = FontSamples.Boxes();
        positioned.RawTables["MATH"] = CreateMathTable(deviceTable: false);
        AssertUsable(positioned, FontSamples.BoxA, positioned.BuildTables(), ["GDEF", "GPOS", "GSUB", "kern", "MATH"]);

        static void AssertUsable(FontBuilder builder, int glyph, SortedDictionary<string, byte[]> tables, string[] tags)
        {
            var expected = FontTestSupport.GetOutline(FontTestSupport.Load(builder), glyph);
            Assert.NotEqual("", expected);
            foreach (var tag in tags)
            {
                if (!tables.TryGetValue(tag, out var table))
                    continue;

                for (var length = 0; length < table.Length; length++)
                {
                    var font = Font.Load(FontBuilder.WriteSfnt(new SortedDictionary<string, byte[]>(tables, StringComparer.Ordinal) { [tag] = table[..length] }));
                    Assert.Equal(expected, FontTestSupport.GetOutline(font, glyph));
                }
            }
        }
    }

    [Fact]
    public void TheNamesOfATruncatedTableAreTheOnesItStillHas()
    {
        // Two records, then their strings: the name 1 in English, and the name 4 the table is cut in.
        byte[] name = [0, 0, 0, 2, 0, 30, 0, 3, 0, 1, 4, 9, 0, 1, 0, 2, 0, 0, 0, 3, 0, 1, 4, 9, 0, 4, 0, 2, 0, 2, 0, (byte)'A', 0, (byte)'B'];
        Assert.Equal("A", NameTable.Find(name, 1));
        Assert.Equal("B", NameTable.Find(name, 4));
        for (var length = 0; length < name.Length; length++)
        {
            var names = new List<string>();
            NameTable.FindAll(name.AsSpan(0, length), 1, names);
            Assert.Equal(length >= 32 ? "A" : null, NameTable.Find(name.AsSpan(0, length), 1));
            Assert.HasCount(length >= 32 ? 1 : 0, names);
            Assert.Null(NameTable.Find(name.AsSpan(0, length), 4));
        }

        // A table that says it has more records than it holds
        name[3] = 200;
        Assert.Equal("A", NameTable.Find(name, 1));
    }

    [Fact]
    public void TheColorsOfAGlyphAreLeftOutWithThePalettes()
    {
        var tables = FontSamples.ColorBoxes().BuildTables();
        Assert.NotNull(Font.Load(FontBuilder.WriteSfnt(tables)).Face.GetColorLayers(FontSamples.ColorA));

        // The layers would all have the color of the text
        var palettes = tables["CPAL"];
        tables["CPAL"] = palettes[..14];
        var face = Font.Load(FontBuilder.WriteSfnt(tables)).Face;
        Assert.Equal(0, face.PaletteCount);
        Assert.Null(face.GetColorLayers(FontSamples.ColorA));

        tables["CPAL"] = palettes;
        tables["COLR"] = tables["COLR"][..14];
        face = Font.Load(FontBuilder.WriteSfnt(tables)).Face;
        Assert.NotEqual(0, face.PaletteCount);
        Assert.Null(face.GetColorLayers(FontSamples.ColorA));

        // A font can have color glyphs without palette: they are drawn in the color of the text
        tables = FontSamples.ColorBoxes().BuildTables();
        tables.Remove("CPAL");
        Assert.NotNull(Font.Load(FontBuilder.WriteSfnt(tables)).Face.GetColorLayers(FontSamples.ColorA));
    }

    [Theory]
    [InlineData("noto-sans-cjk/NotoSansCJKjp-Regular.subset.otf", null)]
    [InlineData("noto-sans-cjk-variable/NotoSansCJKjp-Variable.subset.otf", "wght=650")]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void DamagedTablesOfVerticalTextAreRejectedOrGiveAUsableFont(string path, string? variations)
    {
        // The tables of vertical text are optional, and are read when a vertical line is set: whatever their bytes,
        // loading the font, reading the vertical metrics of every glyph and setting a line throw nothing else than
        // the documented exceptions.
        var data = File.ReadAllBytes(FixtureRoot.GetDirectory() / "fonts" / path);
        var random = new Random(20261013);
        var options = new TextLayoutOptions { WritingMode = TextWritingMode.VerticalRightToLeft, MaxHeight = 60 };
        var tableCount = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(4));
        var damaged = 0;
        var usable = 0;
        for (var table = 0; table < tableCount; table++)
        {
            var record = 12 + (table * 16);
            var tag = Encoding.ASCII.GetString(data, record, 4);
            if (tag is not ("vhea" or "vmtx" or "VORG" or "VVAR" or "BASE"))
                continue;

            var offset = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(record + 8));
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(record + 12));
            for (var iteration = 0; iteration < 150; iteration++)
            {
                // A few bytes of the table, most often of its header, or a table that ends early
                var copy = (byte[])data.Clone();
                if (iteration % 5 == 4)
                {
                    BinaryPrimitives.WriteUInt32BigEndian(copy.AsSpan(record + 12), (uint)random.Next(length));
                }
                else
                {
                    for (var i = random.Next(1, 4); i > 0; i--)
                    {
                        copy[offset + random.Next(iteration % 2 == 0 ? Math.Min(length, 40) : length)] = (byte)random.Next(256);
                    }
                }

                damaged++;
                try
                {
                    var font = Font.Load(copy);
                    if (variations is not null)
                    {
                        font = FontTestSupport.WithVariations(font, variations);
                    }

                    for (var glyph = 0; glyph < font.GlyphCount; glyph++)
                    {
                        font.Face.GetAdvanceHeight(glyph);
                        font.Face.GetVerticalOrigin(glyph, scratch: null, out _, out _);
                    }

                    var layout = TextLayout.Create("\u300C\u65E5\u672C\u300D\u3001\u30FC ABC \u6771\u4EAC\u3002", new TextStyle(font, 20), options);
                    Assert.True(layout.LineCount >= 1);
                    Assert.True(double.IsFinite(layout.Width) && double.IsFinite(layout.Height));
                    usable++;
                }
                catch (Exception exception) when (exception is ImageException or FontException)
                {
                }
            }
        }

        // Every table of vertical text the font has was damaged, and a font is still a font without them
        Assert.True(damaged >= 450, $"Only {damaged} fonts were damaged");
        Assert.True(usable > damaged / 2, $"Only {usable} of {damaged} damaged fonts could be used");
    }

    [Theory]
    [InlineData("head", 12, "magic number")]
    [InlineData("head", 18, "units per em")]
    [InlineData("head", 50, "location format")]
    [InlineData("maxp", 4, "no glyph")]
    [InlineData("hhea", 34, "horizontal metrics")]
    public void AnInvalidHeaderFieldIsRejected(string tag, int offset, string expectedMessage)
    {
        var tables = FontSamples.Boxes().BuildTables();
        var table = (byte[])tables[tag].Clone();

        // Zero the 16-bit field, or set an out-of-range value where zero is valid.
        table[offset] = 0;
        table[offset + 1] = (byte)(tag == "head" && offset == 50 ? 7 : 0);
        tables[tag] = table;

        var exception = Assert.Throws<InvalidImageContentException>(() => Font.Load(FontBuilder.WriteSfnt(tables)));
        Assert.Contains(expectedMessage, exception.Message);
    }

    [Fact]
    public void MalformedGlyphDataIsRejectedWhenTheGlyphIsDecoded()
    {
        // The font loads: the data of a glyph is only read when the glyph is needed.
        static Font LoadWithGlyph(byte[] data)
        {
            var builder = new FontBuilder { CmapFormats = FontCmapFormats.Format4 };
            builder.AddGlyph(FontGlyph.Empty(500));
            builder.AddGlyph(new FontGlyph { AdvanceWidth = 500, RawData = data, BoundsOverride = new FontBounds(0, 0, 10, 10) }, 'a');
            return FontTestSupport.Load(builder);
        }

        // One contour whose last point is the point 3, no instruction, then only two flags.
        byte[] truncated = [0, 1, 0, 0, 0, 0, 0, 10, 0, 10, 0, 3, 0, 0, 1, 1];
        Assert.Throws<InvalidImageContentException>(() => FontTestSupport.GetOutline(LoadWithGlyph(truncated), 1));

        // Two contours that end at the points 3 then 2.
        byte[] decreasing = [0, 2, 0, 0, 0, 0, 0, 10, 0, 10, 0, 3, 0, 2, 0, 0, 1, 1, 1, 1];
        Assert.Throws<InvalidImageContentException>(() => FontTestSupport.GetOutline(LoadWithGlyph(decreasing), 1));

        // A flag repeated more times than there are points.
        byte[] tooManyFlags = [0, 1, 0, 0, 0, 0, 0, 10, 0, 10, 0, 1, 0, 0, 0x09, 5, 0, 0, 0, 0];
        Assert.Throws<InvalidImageContentException>(() => FontTestSupport.GetOutline(LoadWithGlyph(tooManyFlags), 1));

        // Instructions longer than the glyph.
        byte[] longInstructions = [0, 1, 0, 0, 0, 0, 0, 10, 0, 10, 0, 0, 0xFF, 0xFF, 1];
        Assert.Throws<InvalidImageContentException>(() => FontTestSupport.GetOutline(LoadWithGlyph(longInstructions), 1));

        // A glyph shorter than its header.
        Assert.Throws<InvalidImageContentException>(() => FontTestSupport.GetOutline(LoadWithGlyph([0, 1]), 1));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AWoffFileIsExpandedToItsFont(bool compress)
    {
        var builder = FontSamples.Boxes();
        var original = builder.Build();
        var font = Font.Load(FontBuilder.WriteWoff(original, compress));

        Assert.Equal("Meziantou Boxes", font.FamilyName);
        AssertSameFont(Font.Load(original), font, sameGlyphBytes: true);

        // The expanded font is the original one, table for table; only the unused checksum fields may differ.
        Assert.HasCount(original.Length, font.Face.Data.RawBytes);
    }

    [Fact]
    public void TheMetadataAndPrivateDataOfAWoffFileAreKept()
    {
        var sfnt = FontSamples.Boxes().Build();
        var metadata = "\uFEFF<?xml version=\"1.0\" encoding=\"UTF-8\"?><metadata version=\"1.0\"><vendor name=\"Meziantou é\"/></metadata>"u8.ToArray();
        byte[] privateData = [1, 2, 3, 4, 5];
        var expected = "<?xml version=\"1.0\" encoding=\"UTF-8\"?><metadata version=\"1.0\"><vendor name=\"Meziantou é\"/></metadata>";

        foreach (var file in (byte[][])[
            FontBuilder.WriteWoff(sfnt, metadata: metadata, privateData: privateData),
            FontWoff2Writer.WriteContainer(0x00010000, FontWoff2Writer.CreateTables(FontSamples.Boxes(), new FontWoff2Options()), metadata, privateData),
        ])
        {
            var data = Font.Load(file).Face.Data;
            Assert.Equal(expected, data.GetWoffMetadata());
            Assert.Equal(privateData, data.GetWoffPrivateData().ToArray());
            AssertSameFont(Font.Load(sfnt), Font.Load(file), sameGlyphBytes: false);
        }

        // Only one of the blocks.
        var onlyPrivate = Font.Load(FontBuilder.WriteWoff(sfnt, privateData: privateData)).Face.Data;
        Assert.Null(onlyPrivate.GetWoffMetadata());
        Assert.Equal(privateData, onlyPrivate.GetWoffPrivateData().ToArray());
        var onlyMetadata = Font.Load(FontWoff2Writer.WriteContainer(0x00010000, FontWoff2Writer.CreateTables(FontSamples.Boxes(), new FontWoff2Options()), metadata)).Face.Data;
        Assert.Equal(expected, onlyMetadata.GetWoffMetadata());
        Assert.True(onlyMetadata.GetWoffPrivateData().IsEmpty);

        // A font that is not in a container, or a container without the blocks.
        foreach (var file in (byte[][])[sfnt, FontBuilder.WriteWoff(sfnt), FontWoff2Writer.Write(FontSamples.Boxes())])
        {
            var data = Font.Load(file).Face.Data;
            Assert.Null(data.GetWoffMetadata());
            Assert.True(data.GetWoffPrivateData().IsEmpty);
        }
    }

    [Fact]
    public void AMalformedMetadataBlockOfAWoffFileIsReportedWhenItIsRead()
    {
        var sfnt = FontSamples.Boxes().Build();
        var metadata = "<metadata version=\"1.0\"/>"u8.ToArray();
        var woff = FontBuilder.WriteWoff(sfnt, metadata: metadata, privateData: [9, 9]);
        var metadataOffset = (int)BinaryPrimitives.ReadUInt32BigEndian(woff.AsSpan(24));
        var metadataLength = (int)BinaryPrimitives.ReadUInt32BigEndian(woff.AsSpan(28));

        byte[] Edit(byte[] source, Action<byte[]> edit)
        {
            var copy = (byte[])source.Clone();
            edit(copy);
            return copy;
        }

        // The font loads: the blocks are not needed to use it.
        static void AssertInvalidMetadata(byte[] file, string expectedMessage)
        {
            var data = Font.Load(file).Face.Data;
            var exception = Assert.Throws<InvalidFontException>(() => data.GetWoffMetadata());
            Assert.Contains(expectedMessage, exception.Message);
        }

        AssertInvalidMetadata(Edit(woff, data => BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(32), (uint)metadata.Length + 1)), "less than its declared length");
        AssertInvalidMetadata(Edit(woff, data => BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(32), (uint)metadata.Length - 1)), "more than its declared length");
        AssertInvalidMetadata(Edit(woff, data => data[metadataOffset + metadataLength - 1] ^= 0x01), "compressed data");
        AssertInvalidMetadata(Edit(woff, data => BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(28), (uint)metadataLength - 4)), "truncated or corrupted");
        AssertInvalidMetadata(Edit(woff, data => data.AsSpan(metadataOffset, metadataLength).Fill(0xAA)), "malformed compressed data");
        AssertInvalidMetadata(Edit(woff, data => BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(24), (uint)data.Length)), "outside the file");
        AssertInvalidMetadata(Edit(woff, data => BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(32), 0)), "empty document");

        var outsidePrivate = Font.Load(Edit(woff, data => BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(40), (uint)data.Length))).Face.Data;
        Assert.Contains("private data block", Assert.Throws<InvalidFontException>(() => outsidePrivate.GetWoffPrivateData()).Message);

        // WOFF2: the blocks must follow the compressed tables, so only their content can be malformed.
        var woff2 = FontWoff2Writer.WriteContainer(0x00010000, FontWoff2Writer.CreateTables(FontSamples.Boxes(), new FontWoff2Options()), metadata);
        AssertInvalidMetadata(Edit(woff2, data => BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(36), (uint)metadata.Length + 1)), "less than its declared length");
        AssertInvalidMetadata(Edit(woff2, data => BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(36), (uint)metadata.Length - 1)), "more than its declared length");
        var woff2Offset = (int)BinaryPrimitives.ReadUInt32BigEndian(woff2.AsSpan(28));
        var woff2Length = (int)BinaryPrimitives.ReadUInt32BigEndian(woff2.AsSpan(32));
        AssertInvalidMetadata(Edit(woff2, data => data.AsSpan(woff2Offset, woff2Length).Fill(0xFF)), "malformed compressed data");

        // The document is bounded by the limit of the bytes a font keeps, and expanded in temporary storage.
        var limited = new FontLoadOptions { Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxFontBytes = sfnt.Length + 64 } } };
        var huge = Font.Load(Edit(woff, data => BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(32), (uint)sfnt.Length + 65)), limited).Face.Data;
        var limitException = Assert.Throws<FontResourceLimitException>(() => huge.GetWoffMetadata());
        Assert.Equal(FontResourceLimitKind.FontBytes, limitException.Kind);

        var smallScope = new FontLoadOptions { Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxLiveAllocationBytes = metadata.Length - 1 } } };
        var scoped = Font.Load(woff, smallScope).Face.Data;
        // The buffer is rented from the environment of the font: here an allocation scope of Imaging, which throws its own exception.
        var scopeException = Assert.Throws<ImageResourceLimitException>(() => scoped.GetWoffMetadata());
        Assert.Equal(ImageResourceLimitKind.LiveAllocationBytes, scopeException.Kind);
    }

    [Fact]
    public void TheBlocksOfAWoffFileCountWithTheFontAgainstItsLimit()
    {
        var sfnt = FontSamples.Boxes().Build();
        byte[] privateData = new byte[1000];
        static FontLoadOptions Options(long fontBytes) => new() { Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxFontBytes = fontBytes } } };

        // WOFF: the font is exactly the original one; the private data is kept next to it.
        var woff = FontBuilder.WriteWoff(sfnt, privateData: privateData);
        Assert.HasCount(1000, Font.Load(woff, Options(sfnt.Length + 1000)).Face.Data.GetWoffPrivateData().ToArray());
        var exception = Assert.Throws<ImageResourceLimitException>(() => Font.Load(woff, Options(sfnt.Length + 999)));
        Assert.Equal(ImageResourceLimitKind.FontBytes, exception.Kind);
        Assert.Equal(sfnt.Length + 1000, exception.Requested);

        // WOFF2: the rebuilt font has its glyphs padded to four bytes.
        var tables = FontWoff2Writer.CreateTables(FontSamples.Boxes(), new FontWoff2Options());
        var rebuiltLength = Font.Load(FontWoff2Writer.WriteContainer(0x00010000, tables)).Face.Data.RawBytes.Length;
        var woff2 = FontWoff2Writer.WriteContainer(0x00010000, tables, privateData: privateData);
        Assert.HasCount(1000, Font.Load(woff2, Options(rebuiltLength + 1000)).Face.Data.GetWoffPrivateData().ToArray());
        exception = Assert.Throws<ImageResourceLimitException>(() => Font.Load(woff2, Options(rebuiltLength + 999)));
        Assert.Equal(ImageResourceLimitKind.FontBytes, exception.Kind);
        Assert.Equal(rebuiltLength + 1000, exception.Requested);
    }

    [Fact]
    public void AMalformedWoffFileIsRejected()
    {
        var woff = FontBuilder.WriteWoff(FontSamples.Boxes().Build());
        const int Directory = 44;

        // The glyf table is the third one (OS/2, cmap, glyf) and is stored compressed.
        const int Glyf = Directory + (2 * 20);
        Assert.Equal("glyf"u8, woff.AsSpan(Glyf, 4));
        var offset = (int)BinaryPrimitives.ReadUInt32BigEndian(woff.AsSpan(Glyf + 4));
        var compressedLength = (int)BinaryPrimitives.ReadUInt32BigEndian(woff.AsSpan(Glyf + 8));
        var originalLength = (int)BinaryPrimitives.ReadUInt32BigEndian(woff.AsSpan(Glyf + 12));
        Assert.True(compressedLength < originalLength);

        byte[] Edit(Action<byte[]> edit)
        {
            var copy = (byte[])woff.Clone();
            edit(copy);
            return copy;
        }

        // A table declared longer or shorter than what its data expands to, with the size of the font that goes with it.
        var fontLength = (int)BinaryPrimitives.ReadUInt32BigEndian(woff.AsSpan(16));
        byte[] EditLength(int difference) => Edit(data =>
        {
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(Glyf + 12), (uint)(originalLength + difference));
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(16), (uint)(fontLength + difference));
        });
        AssertInvalid(EditLength(4), "glyf");
        AssertInvalid(EditLength(-4), "glyf");

        // The size of the font, the length of the file and the reserved field of the header.
        AssertInvalid(Edit(data => BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(16), (uint)fontLength + 4)), "size");
        AssertInvalid(Edit(data => BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(16), (uint)fontLength - 1)), "size");
        AssertInvalid(Edit(data => BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(16), 0)), "size");
        AssertInvalid(Edit(data => BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(8), (uint)data.Length - 4)), "length");
        AssertInvalid([.. woff, 0, 0, 0, 0], "length");
        AssertInvalid(Edit(data => data[15] = 1), "reserved");

        // Compressed data cut before its end, or without its checksum, or with a wrong checksum.
        AssertInvalid(Edit(data => BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(Glyf + 8), (uint)compressedLength / 2)), "glyf");
        AssertInvalid(Edit(data => BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(Glyf + 8), (uint)compressedLength - 4)), "glyf");
        AssertInvalid(Edit(data => BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(Glyf + 8), 0)), "ends before");
        AssertInvalid(Edit(data => data[offset + compressedLength - 1] ^= 0x01), "glyf");

        // Data that is not a zlib stream, and a zlib stream that asks for a preset dictionary (the header 78 BB), which
        // the decompressor reports as an I/O error.
        AssertInvalid(Edit(data => data.AsSpan(offset, compressedLength).Fill(0xAA)), "glyf");
        AssertInvalid(Edit(data => new byte[] { 0x78, 0xBB }.CopyTo(data.AsSpan(offset))), "glyf");

        // A table longer compressed than expanded, and a table outside the file.
        AssertInvalid(Edit(data => BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(Glyf + 12), (uint)compressedLength - 1)), "glyf");
        AssertInvalid(Edit(data => BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(Glyf + 4), (uint)data.Length)), "glyf");

        // A collection, a file inside a file, a directory longer than the file.
        AssertInvalid(Edit(data => "ttcf"u8.CopyTo(data.AsSpan(4))), "collection");
        AssertInvalid(Edit(data => "wOFF"u8.CopyTo(data.AsSpan(4))), "another WOFF");
        AssertInvalid(Edit(data => BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(12), 5000)), "truncated");
        Assert.Throws<InvalidImageContentException>(() => Font.Load(woff.AsSpan(0, 20)));

        static void AssertInvalid(byte[] data, string expectedMessage)
        {
            var exception = Assert.Throws<InvalidImageContentException>(() => Font.Load(data));
            Assert.Contains(expectedMessage, exception.Message);
            Assert.Equal(ImageFormat.Unknown, exception.Format);
        }
    }

    [Fact]
    public void TheFontOfAContainerIsLimitedBeforeItIsExpanded()
    {
        var builder = FontSamples.Boxes();
        var sfntLength = builder.Build().Length;
        static FontLoadOptions Options(long fontBytes) => new() { Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxFontBytes = fontBytes } } };

        // WOFF: the font is exactly the original one, and smaller in the file.
        var woff = FontBuilder.WriteWoff(builder.Build());
        Assert.HasCountLessThan(sfntLength, woff);
        Assert.Equal(13, Font.Load(woff, Options(sfntLength)).GlyphCount);
        var exception = Assert.Throws<ImageResourceLimitException>(() => Font.Load(woff, Options(sfntLength - 1)));
        Assert.Equal(ImageResourceLimitKind.FontBytes, exception.Kind);
        Assert.Equal(sfntLength - 1, exception.Limit);
        Assert.Equal(sfntLength, exception.Requested);

        // A table that declares four gigabytes is refused without being expanded.
        var huge = (byte[])woff.Clone();
        BinaryPrimitives.WriteUInt32BigEndian(huge.AsSpan(44 + (2 * 20) + 12), uint.MaxValue);
        exception = Assert.Throws<ImageResourceLimitException>(() => Font.Load(huge));
        Assert.Equal(ImageResourceLimitKind.FontBytes, exception.Kind);
        Assert.Equal(ImageResourceLimits.DefaultMaxFontBytes, exception.Limit);

        // WOFF2: the rebuilt font has its glyphs padded to four bytes.
        var woff2 = FontWoff2Writer.Write(builder);
        var rebuiltLength = Font.Load(woff2).Face.Data.RawBytes.Length;
        Assert.Equal(13, Font.Load(woff2, Options(rebuiltLength)).GlyphCount);
        exception = Assert.Throws<ImageResourceLimitException>(() => Font.Load(woff2, Options(rebuiltLength - 1)));
        Assert.Equal(ImageResourceLimitKind.FontBytes, exception.Kind);
        Assert.Equal(rebuiltLength, exception.Requested);

        // The tables of a WOFF2 file are expanded in temporary storage, which has its own limit.
        var small = new FontLoadOptions { Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxLiveAllocationBytes = 64 } } };
        exception = Assert.Throws<ImageResourceLimitException>(() => Font.Load(woff2, small));
        Assert.Equal(ImageResourceLimitKind.LiveAllocationBytes, exception.Kind);

        // Tables that declare more than a font can be are refused before the stream is expanded.
        var tables = FontWoff2Writer.CreateTables(builder, new FontWoff2Options());
        tables[0] = tables[0] with { OriginalLength = int.MaxValue, Data = [] };
        tables.Add(tables[0] with { Tag = "TST1" });
        exception = Assert.Throws<ImageResourceLimitException>(() => Font.Load(FontWoff2Writer.WriteContainer(0x00010000, tables)));
        Assert.Equal(ImageResourceLimitKind.FontBytes, exception.Kind);
    }

    [Fact]
    public void TheFileOfAContainerIsNotCopied()
    {
        // 1 MiB of data that does not compress: the font is as large as the file
        var builder = FontSamples.Boxes();
        var random = new byte[1024 * 1024];
        var state = 42u;
        for (var i = 0; i < random.Length; i++)
        {
            state = unchecked((state * 1664525) + 1013904223);
            random[i] = (byte)(state >> 24);
        }

        builder.RawTables["TEST"] = random;
        var woff = FontBuilder.WriteWoff(builder.Build());
        var environment = new PooledFontEnvironment(FontResourceLimits.Default, 16 * 1024 * 1024);
        FontLoader.Load(woff, environment);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var face = FontLoader.Load(woff, environment)[0];
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(allocated < face.Data.RawBytes.Length + (512 * 1024), $"{allocated} bytes");
        Assert.True(face.TryGetTable(0x54455354, out var table));
        Assert.True(table.Span.SequenceEqual(random));
    }

    [Fact]
    public void TheFacesOfAWoff2CollectionAreLimitedBeforeItIsExpanded()
    {
        // A header, the directory of one table (maxp, 6 bytes), then the collection: its version and its number of faces, a 255UInt16
        static byte[] Write(int faces)
        {
            var file = new byte[48 + 2 + 4 + 3];
            "wOF2ttcf"u8.CopyTo(file);
            BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(8), (uint)file.Length);
            BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(12), 1);
            file[48] = 4;
            file[49] = 6;
            BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(50), 0x00010000);
            file[54] = 253;
            BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(55), (ushort)faces);
            return file;
        }

        var environment = new PooledFontEnvironment(new FontResourceLimits { MaxCollectionFaces = 300 }, 1024 * 1024);
        var exception = Assert.Throws<FontResourceLimitException>(() => FontLoader.Load(Write(301), environment));
        Assert.Equal(FontResourceLimitKind.CollectionFaces, exception.Kind);
        Assert.Equal(300, exception.Limit);
        Assert.Equal(301, exception.Requested);

        // Within the limit, the directories of the faces are read: the file has none.
        Assert.Throws<InvalidFontException>(() => FontLoader.Load(Write(300), environment));
    }

    [Theory]
    [InlineData(true, false, 0)]
    [InlineData(true, true, 0)]
    [InlineData(false, false, 0)]
    [InlineData(true, false, 1)]
    [InlineData(true, false, 2)]
    [InlineData(true, true, 3)]
    [InlineData(false, false, 3)]
    public void AWoff2FileIsRebuiltToItsFont(bool transformGlyphs, bool explicitBoxes, int metricsFlags)
    {
        var options = new FontWoff2Options { TransformGlyphs = transformGlyphs, ExplicitBoundingBoxes = explicitBoxes, HorizontalMetricsFlags = metricsFlags };
        foreach (var create in (Func<FontBuilder>[])[CreateBoxesWithSharedAdvances, FontSamples.Curves, FontSamples.Deltas])
        {
            var builder = create();

            // A table the format has no short code for.
            builder.RawTables["TEST"] = [1, 2, 3, 4, 5];
            var expected = FontTestSupport.Load(builder);
            var actual = Font.Load(FontWoff2Writer.Write(builder, options));

            AssertSameFont(expected, actual, sameGlyphBytes: !transformGlyphs);
            Assert.True(actual.Face.TryGetTable(0x54455354, out var custom));
            Assert.Equal(new byte[] { 1, 2, 3, 4, 5 }, custom.ToArray());
        }

        static FontBuilder CreateBoxesWithSharedAdvances()
        {
            // Trailing glyphs that share an advance: the horizontal metrics then have their two parts.
            var builder = FontSamples.Boxes();
            builder.CompactHorizontalMetrics = true;
            builder.AddGlyph(FontGlyph.Rectangle(600, 30, 0, 100, 100));
            builder.AddGlyph(FontGlyph.Empty(600));
            builder.AddGlyph(FontGlyph.Rectangle(600, -20, 0, 100, 100));
            return builder;
        }
    }

    [Fact]
    public void AMalformedWoff2FileIsRejected()
    {
        // The transformed glyph table: a header of 36 bytes with the lengths of seven streams, then the streams.
        static int StreamOffset(byte[] table, int stream)
        {
            var offset = 36;
            for (var i = 0; i < stream; i++)
            {
                offset += (int)BinaryPrimitives.ReadUInt32BigEndian(table.AsSpan(8 + (i * 4)));
            }

            return offset;
        }

        const int ContourCounts = 0;
        const int PointCounts = 1;
        const int Boxes = 5;

        static byte[] Write(Func<List<FontWoff2Table>, IEnumerable<FontWoff2Table>> edit, FontWoff2Options? options = null)
            => FontWoff2Writer.WriteContainer(0x00010000, [.. edit(FontWoff2Writer.CreateTables(FontSamples.Boxes(), options ?? new FontWoff2Options()))]);

        static byte[] EditGlyphs(Action<byte[]> edit)
        {
            return Write(tables => tables.Select(table =>
            {
                if (table.Tag != "glyf")
                    return table;

                var data = (byte[])table.Data.Clone();
                edit(data);
                return table with { Data = data };
            }));
        }

        // The file as written is valid.
        Assert.Equal(13, Font.Load(Write(tables => tables)).GlyphCount);

        // The glyph 1 is a space, the glyph 2 a square, the glyph 10 a composite.
        AssertInvalid(EditGlyphs(data => BinaryPrimitives.WriteInt16BigEndian(data.AsSpan(StreamOffset(data, ContourCounts) + (2 * 2)), -2)), "-2 contours");
        AssertInvalid(EditGlyphs(data => data[StreamOffset(data, Boxes)] |= 0x40), "without outline");
        AssertInvalid(EditGlyphs(data => data[StreamOffset(data, Boxes) + 1] &= 0xDF), "composite glyph");
        AssertInvalid(EditGlyphs(data => data[StreamOffset(data, PointCounts)] = 0), "contour without point");
        AssertInvalid(EditGlyphs(data => BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(6), 2)), "location format 2");
        AssertInvalid(EditGlyphs(data => BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(6), 1)), "disagree");
        AssertInvalid(EditGlyphs(data => BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(8), 4)), "truncated");
        AssertInvalid(EditGlyphs(data => BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(32), uint.MaxValue)), "truncated");
        AssertInvalid(EditGlyphs(data => BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(4), 200)), "truncated");

        // The transformations the format does not define, or applies to other tables.
        AssertInvalid(Write(tables => tables.Select(table => table.Tag == "cmap" ? table with { Version = 1 } : table)), "transformation 1");
        AssertInvalid(Write(tables => tables.Select(table => table.Tag == "hmtx" ? table with { Version = 2 } : table)), "transformation 2");
        AssertInvalid(Write(tables => tables.Select(table => table.Tag == "glyf" ? table with { Version = 1 } : table)), "transformation 1");
        AssertInvalid(Write(tables => tables.Select(table => table.Tag == "loca" ? table with { Data = [0, 0] } : table)), "always empty");
        AssertInvalid(Write(tables => tables.Where(table => table.Tag != "loca")), "not transformed together");
        AssertInvalid(Write(tables => tables.Select(table => table.Tag == "loca" ? table with { Version = 3, Data = new byte[28] } : table)), "not transformed together");
        AssertInvalid(Write(tables => tables.Append(tables.Single(table => table.Tag == "head"))), "listed twice");

        // Transformed horizontal metrics: flags that omit nothing or that are not defined, missing data, missing tables.
        var metrics = new FontWoff2Options { HorizontalMetricsFlags = 3 };
        Assert.Equal(13, Font.Load(Write(tables => tables, metrics)).GlyphCount);
        AssertInvalid(Write(tables => tables, new FontWoff2Options { HorizontalMetricsFlags = 4 }), "flags 0x04");
        AssertInvalid(Write(tables => tables.Select(table => table.Tag == "hmtx" ? table with { Data = [0, .. table.Data.AsSpan(1)] } : table), metrics), "flags 0x00");
        AssertInvalid(Write(tables => tables.Select(table => table.Tag == "hmtx" ? table with { Data = table.Data[..^1] } : table), metrics), "truncated");
        AssertInvalid(Write(tables => tables.Where(table => table.Tag != "hhea"), metrics), "does not have the tables");
        AssertInvalid(Write(tables => tables.Where(table => table.Tag != "maxp"), metrics), "does not have the tables");

        // The container: no table, a compressed stream that is cut, too long, too short, or not a Brotli stream.
        var valid = Write(tables => tables);
        AssertInvalid(Write(_ => []), "no table");
        var compressedLength = (int)BinaryPrimitives.ReadUInt32BigEndian(valid.AsSpan(20));
        var streamOffset = valid.Length - ((compressedLength + 3) & ~3);
        AssertInvalid(Edit(valid, data => BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(20), (uint)compressedLength - 10)), "WOFF2");
        AssertInvalid(Edit(valid, data => BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(20), (uint)compressedLength + 100)), "truncated");
        AssertInvalid(Edit(valid, data => data.AsSpan(streamOffset, compressedLength).Fill(0xFF)), "WOFF2");

        // The first entry of the directory is the OS/2 table: a known tag and a length of 96, in one byte.
        Assert.Equal((byte)96, valid[49]);
        AssertInvalid(Edit(valid, data => data[49] = 95), "longer than its tables");
        AssertInvalid(Edit(valid, data => data[49] = 97), "WOFF2");

        // A length with a leading zero, or of more than 32 bits.
        AssertInvalid(WithFileLength([.. valid.AsSpan(0, 49), 0x80, 96, .. valid.AsSpan(50)]), "malformed length");
        AssertInvalid(WithFileLength([.. valid.AsSpan(0, 49), 0x9F, 0xFF, 0xFF, 0xFF, 0x7F, .. valid.AsSpan(50)]), "malformed length");
        AssertInvalid(WithFileLength([.. valid.AsSpan(0, 49), 0x81, 0x80, 0x80, 0x80, 0x80, 0x00, .. valid.AsSpan(50)]), "malformed length");
        Assert.Throws<InvalidImageContentException>(() => Font.Load(valid.AsSpan(0, 30)));

        // The header gives the size of the file, and the file ends with its last block.
        AssertInvalid(Edit(valid, data => BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(8), (uint)data.Length - 4)), "another length than its size");
        AssertInvalid(WithFileLength([.. valid, 0, 0, 0, 0]), "after its last block");

        static byte[] WithFileLength(byte[] data)
        {
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(8), (uint)data.Length);
            return data;
        }

        static byte[] Edit(byte[] data, Action<byte[]> edit)
        {
            var copy = (byte[])data.Clone();
            edit(copy);
            return copy;
        }

        static void AssertInvalid(byte[] data, string expectedMessage)
        {
            var exception = Assert.Throws<InvalidImageContentException>(() => Font.Load(data));
            Assert.Contains(expectedMessage, exception.Message);
            Assert.Equal(ImageFormat.Unknown, exception.Format);
        }
    }

    [Fact]
    public void EveryTruncationOfAContainerIsRejected()
    {
        // A container is read whole, then expanded: a prefix never gives a font.
        foreach (var data in (byte[][])[FontBuilder.WriteWoff(FontSamples.Boxes().Build()), FontWoff2Writer.Write(FontSamples.Boxes(), new FontWoff2Options { HorizontalMetricsFlags = 3 })])
        {
            // The files end with up to three bytes of padding.
            for (var length = 0; length < data.Length - 3; length++)
            {
                try
                {
                    Font.Load(data.AsSpan(0, length));
                    Assert.Fail($"The first {length} bytes of a container of {data.Length} bytes were accepted");
                }
                catch (Exception exception) when (exception is InvalidImageContentException or UnknownImageFormatException)
                {
                }
            }
        }
    }

    /// <summary>Asserts that two fonts have the same tables, or the same glyphs when the glyph tables were written again.</summary>
    [Fact]
    public void AFontExposesTheFieldsOfItsHeaderTables()
    {
        var builder = FontSamples.Boxes();
        builder.WidthClass = 3;
        builder.SubscriptYOffset = 150;
        builder.SuperscriptYOffset = 350;
        builder.ItalicAngle = -12.5;
        builder.IsItalic = true;
        var face = FontTestSupport.Load(builder).Face;

        Assert.Equal(3, face.HeadFlags);
        Assert.Equal(2, face.MacStyle);
        Assert.Equal((-640, -192, 1024, 960), (face.XMin, face.YMin, face.XMax, face.YMax));
        Assert.Equal(4, face.Os2Version);
        Assert.Equal(670, face.AverageCharWidth);
        Assert.Equal(3, face.WidthClass);
        Assert.Equal(0x0001, face.Selection);
        Assert.Equal(150, face.SubscriptYOffset);
        Assert.Equal(350, face.SuperscriptYOffset);
        Assert.Equal(-12.5, face.ItalicAngle);
        Assert.False(face.HasVerticalMetrics);
        Assert.Equal((0, 0, 0), (face.VerticalAscender, face.VerticalDescender, face.VerticalLineGap));

        // A font without OS/2 table has the default width class.
        builder = FontSamples.Boxes();
        builder.OmitOs2 = true;
        face = FontTestSupport.Load(builder).Face;
        Assert.Equal((0, 5, 0, 0), (face.Os2Version, face.WidthClass, face.Selection, face.SubscriptYOffset));
    }

    [Fact]
    public void TheSideBearingsOfTheGlyphsAreThoseOfTheMetricsTables()
    {
        var face = FontTestSupport.Load(FontSamples.Boxes()).Face;
        Assert.Equal(128, face.GetLeftSideBearing(FontSamples.BoxA));
        Assert.Equal(64, face.GetLeftSideBearing(FontSamples.BoxB));
        Assert.Equal(0, face.GetLeftSideBearing(FontSamples.BoxC));
        Assert.Equal(0, face.GetLeftSideBearing(-1));
        Assert.Equal(0, face.GetLeftSideBearing(face.GlyphCount));
        Assert.Equal(0, face.GetTopSideBearing(FontSamples.BoxA));

        // The glyphs after the last metric have their bearing alone.
        var compact = FontSamples.Boxes();
        compact.CompactHorizontalMetrics = true;
        face = FontTestSupport.Load(compact).Face;
        Assert.Equal(64, face.GetLeftSideBearing(FontSamples.HyphenGlyph));
        Assert.Equal(128, face.GetLeftSideBearing(FontSamples.BoxA));
    }

    [Fact]
    public void TheBoxOfAGlyphIsTheOneTheFontDeclaresOrTheOneOfItsOutline()
    {
        var face = FontTestSupport.Load(FontSamples.Boxes()).Face;
        using var scratch = new GlyphScratch(AllocationScope.Create(configuration: null, "FontTests"));
        Assert.True(face.TryGetGlyphBounds(FontSamples.BoxA, scratch, out var bounds));
        Assert.Equal(new GlyphBox(128, 0, 896, 768), bounds);
        Assert.True(face.TryGetGlyphBounds(11, scratch, out bounds));
        Assert.Equal(new GlyphBox(160, 0, 736, 768), bounds);
        Assert.False(face.TryGetGlyphBounds(FontSamples.SpaceGlyph, scratch, out _));
        Assert.False(face.TryGetGlyphBounds(face.GlyphCount, scratch, out _));

        // A declared box whose sides are swapped has them put back in order. Its first side places the glyph at its left side
        // bearing, 10 here: the outline is moved too.
        var swapped = new FontBuilder { CmapFormats = FontCmapFormats.Format4 };
        swapped.AddGlyph(FontGlyph.Empty(500));
        var glyph = FontGlyph.Polygons(500, [(10, 20), (40, 20), (40, 60)]);
        glyph.BoundsOverride = new FontBounds(40, 60, 10, 20);
        glyph.LeftSideBearing = 10;
        swapped.AddGlyph(glyph, 'a');
        var swappedFont = FontTestSupport.Load(swapped);
        Assert.True(swappedFont.Face.TryGetGlyphBounds(1, scratch, out bounds));
        Assert.Equal(new GlyphBox(-20, 20, 10, 60), bounds);
        Assert.Equal("M-20,20L10,20L10,60L-20,20Z", FontTestSupport.GetOutline(swappedFont, 1));

        // A CFF outline has no declared box: the box of its points, rounded outward.
        var cff = new FontCffWriter();
        cff.CharStrings.Add(new FontCharstring().Op(FontCharstring.RMoveTo, 10, 20).Op(FontCharstring.RLineTo, 30, 0).Op(FontCharstring.RLineTo, 0, 40).Op(FontCharstring.EndChar).ToArray());
        cff.CharStrings.Add(new FontCharstring().Op(FontCharstring.EndChar).ToArray());
        face = LoadCff(cff).Face;
        Assert.True(face.TryGetGlyphBounds(0, scratch, out bounds));
        Assert.Equal(new GlyphBox(10, 20, 40, 60), bounds);
        Assert.False(face.TryGetGlyphBounds(1, scratch, out _));
    }

    [Fact]
    public void TheBoxOfAGlyphIsPlacedAsItsOutline()
    {
        var builder = new FontBuilder { CmapFormats = FontCmapFormats.Format4 };
        builder.AddGlyph(FontGlyph.Empty(500));

        // A glyph whose left side bearing is not the left of its points
        var moved = FontGlyph.Rectangle(600, 0, 0, 200, 300);
        moved.LeftSideBearing = 228;
        var movedId = builder.AddGlyph(moved, 'a');

        // A composite glyph with its own bearing, one that has the metrics of its component, and one that has those of the
        // component of its component
        var own = FontGlyph.Composite(600, new FontComponent { GlyphId = movedId, Argument1 = 50 });
        own.BoundsOverride = new FontBounds(50, 0, 250, 300);
        own.LeftSideBearing = 5;
        var ownId = builder.AddGlyph(own, 'b');
        var shared = FontGlyph.Composite(600, new FontComponent { GlyphId = ownId, Argument1 = -20 }, new FontComponent { GlyphId = movedId, Argument1 = 100, UseMyMetrics = true });
        shared.BoundsOverride = new FontBounds(30, 0, 300, 300);
        shared.LeftSideBearing = 7;
        var sharedId = builder.AddGlyph(shared, 'c');
        var nested = FontGlyph.Composite(600, new FontComponent { GlyphId = sharedId, Argument1 = 10, UseMyMetrics = true });
        nested.BoundsOverride = new FontBounds(40, 0, 310, 300);
        nested.LeftSideBearing = 9;
        var nestedId = builder.AddGlyph(nested, 'd');

        // A composite glyph that refers to itself has no outline: its box is the one it declares, at its own bearing
        var malformed = FontGlyph.Composite(600, new FontComponent { GlyphId = nestedId + 1, UseMyMetrics = true });
        malformed.BoundsOverride = new FontBounds(10, 0, 40, 30);
        malformed.LeftSideBearing = 12;
        var malformedId = builder.AddGlyph(malformed, 'e');

        var font = FontTestSupport.Load(builder);
        using var scratch = new GlyphScratch(AllocationScope.Create(configuration: null, "FontTests"));
        Assert.True(font.Face.TryGetGlyphBounds(movedId, scratch, out var bounds));
        Assert.Equal(new GlyphBox(228, 0, 428, 300), bounds);
        Assert.Equal("M228,0L228,300L428,300L428,0L228,0Z", FontTestSupport.GetOutline(font, movedId));
        Assert.True(font.Face.TryGetGlyphBounds(malformedId, scratch, out bounds));
        Assert.Equal(new GlyphBox(12, 0, 42, 30), bounds);

        foreach (var (glyphId, origin) in new[] { (ownId, 45), (sharedId, -228), (nestedId, -228) })
        {
            var declared = builder.Glyphs[glyphId].BoundsOverride!.Value;
            Assert.True(font.Face.TryGetGlyphBounds(glyphId, scratch, out bounds));
            Assert.Equal(new GlyphBox(declared.XMin - origin, 0, declared.XMax - origin, 300), bounds);

            // The declared boxes are those of the points: the outline is in the same place
            var sink = new GlyphBoundsSink();
            var budget = new GlyphBudget(font.Face.Data.Limits);
            font.Face.DecodeOutline(glyphId, sink, scratch, ref budget);
            Assert.Equal((bounds.XMin, bounds.XMax), ((int)sink.MinX, (int)sink.MaxX));
        }
    }

    [Fact]
    public void TheLayersOfAColorGlyphOfVersion0AreItsRecords()
    {
        var face = FontTestSupport.Load(FontSamples.ColorBoxes()).Face;
        Assert.Equal([new ColorLayer(3, 0), new ColorLayer(4, 1), new ColorLayer(5, CpalTable.Foreground)], face.GetColorLayers(FontSamples.ColorA));
        Assert.Equal([new ColorLayer(7, 2), new ColorLayer(8, 3)], face.GetColorLayers(FontSamples.ColorB));
        Assert.Null(face.GetColorLayers(FontSamples.SpaceGlyph));
        Assert.Null(face.GetColorLayers(-1));
        Assert.Null(FontTestSupport.Load(FontSamples.Boxes()).Face.GetColorLayers(FontSamples.BoxA));
    }

    [Fact]
    public void TheMathTableGivesTheConstantsAndTheGlyphsOfMathematicalLayout()
    {
        var builder = FontSamples.Boxes();
        builder.RawTables["MATH"] = CreateMathTable(deviceTable: false);
        var face = FontTestSupport.Load(builder).Face;

        Assert.True(face.HasMathTable);
        Assert.Equal(70, face.GetMathConstant(MathConstant.ScriptPercentScaleDown));
        Assert.Equal(50, face.GetMathConstant(MathConstant.ScriptScriptPercentScaleDown));
        Assert.Equal(1500, face.GetMathConstant(MathConstant.DelimitedSubFormulaMinHeight));
        Assert.Equal(1200, face.GetMathConstant(MathConstant.DisplayOperatorMinHeight));
        Assert.Equal(100, face.GetMathConstant(MathConstant.MathLeading));
        Assert.Equal(250, face.GetMathConstant(MathConstant.AxisHeight));
        Assert.Equal(150, face.GetMathConstant(MathConstant.RadicalKernAfterDegree));
        Assert.Equal(60, face.GetMathConstant(MathConstant.RadicalDegreeBottomRaisePercent));

        Assert.True(face.TryGetMathItalicsCorrection(FontSamples.BoxA, out var italicsCorrection));
        Assert.Equal(40, italicsCorrection);
        Assert.False(face.TryGetMathItalicsCorrection(FontSamples.BoxB, out _));
        Assert.True(face.TryGetMathTopAccentAttachment(FontSamples.BoxA, out var accent));
        Assert.Equal(300, accent);
        Assert.True(face.IsMathExtendedShape(FontSamples.BoxC));
        Assert.False(face.IsMathExtendedShape(FontSamples.BoxA));
        Assert.Equal(20, face.MathMinConnectorOverlap);

        var construction = face.GetMathGlyphConstruction(FontSamples.BoxB, isVertical: true);
        Assert.NotNull(construction);
        Assert.Equal([new MathGlyphVariant(3, 512), new MathGlyphVariant(4, 1024)], construction.Variants);
        Assert.Equal([new MathGlyphPart(5, 0, 50, 300, IsExtender: false), new MathGlyphPart(6, 50, 50, 400, IsExtender: true)], construction.AssemblyParts);
        Assert.Equal(7, construction.AssemblyItalicsCorrection);
        Assert.Null(face.GetMathGlyphConstruction(FontSamples.BoxB, isVertical: false));
        Assert.Null(face.GetMathGlyphConstruction(FontSamples.BoxA, isVertical: true));

        // A font without the table, and a table of an unknown version, have no mathematical data.
        face = FontTestSupport.Load(FontSamples.Boxes()).Face;
        Assert.False(face.HasMathTable);
        Assert.Equal(0, face.GetMathConstant(MathConstant.AxisHeight));
        Assert.Null(face.GetMathGlyphConstruction(FontSamples.BoxB, isVertical: true));
        builder = FontSamples.Boxes();
        var unknown = CreateMathTable(deviceTable: false);
        unknown[1] = 2;
        builder.RawTables["MATH"] = unknown;
        Assert.False(FontTestSupport.Load(builder).Face.HasMathTable);
    }

    [Fact]
    public void TheValuesOfTheMathTableVaryWithTheInstance()
    {
        // A variation index device table on the axis height, whose delta is in the store of the GDEF table.
        var builder = FontSamples.Variable();
        builder.RawTables["MATH"] = CreateMathTable(deviceTable: true);
        var store = new FontVariationStore();
        store.Regions.Add(new FontVariationRegion((0, 1, 1), (0, 0, 0)));
        var items = new FontVariationSubtable { Regions = [0] };
        items.Items.Add([100]);
        store.Subtables.Add(items);
        var gdef = new FontWriter();
        gdef.UInt16(1);
        gdef.UInt16(3);
        gdef.Zeros(10);
        gdef.UInt32(18);
        var gdefHeader = gdef.ToArray();
        builder.RawTables["GDEF"] = [.. gdefHeader, .. FontVariationWriter.WriteStore(store, builder.Axes.Count)];
        var font = FontTestSupport.Load(builder);

        Assert.Equal(250, font.Face.GetMathConstant(MathConstant.AxisHeight));
        Assert.Equal(350, FontTestSupport.WithVariations(font, "wght=900").Face.GetMathConstant(MathConstant.AxisHeight));
    }

    [Fact]
    public void TheSubscriptAndSuperscriptOffsetsVaryWithTheInstance()
    {
        var builder = FontSamples.Variable();
        builder.SubscriptYOffset = 150;
        builder.SuperscriptYOffset = 350;
        builder.WidthClass = 5;
        var items = builder.MetricVariations!.Subtables[0].Items;
        builder.MetricVariationItems["sbyo"] = (0, items.Count);
        items.Add([30, -10]);
        builder.MetricVariationItems["spyo"] = (0, items.Count);
        items.Add([-40, 0]);
        var font = FontTestSupport.Load(builder);

        Assert.Equal((150, 350), (font.Face.SubscriptYOffset, font.Face.SuperscriptYOffset));
        var bold = FontTestSupport.WithVariations(font, "wght=900").Face;
        Assert.Equal((180, 310), (bold.SubscriptYOffset, bold.SuperscriptYOffset));
    }

    /// <summary>
    /// Creates a MATH table: constants (the value records are 100 and more, the axis height 250), an italics correction
    /// and a top accent attachment for A, C as an extended shape, and the vertical construction of B (two variants and
    /// an assembly of two parts).
    /// </summary>
    private static byte[] CreateMathTable(bool deviceTable)
    {
        var table = new byte[deviceTable ? 328 : 322];
        void Write(int position, int value) => BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(position), (ushort)value);

        // Header: version 1.0, MathConstants at 10, MathGlyphInfo at 224, MathVariants at 266.
        Write(0, 1);
        Write(4, 10);
        Write(6, 224);
        Write(8, 266);

        // MathConstants: the four scalars, 51 value records, then the raise of the degree of a radical.
        Write(10, 70);
        Write(12, 50);
        Write(14, 1500);
        Write(16, 1200);
        for (var i = 0; i < 51; i++)
        {
            Write(18 + (i * 4), i == 1 ? 250 : 100 + i);
        }

        Write(222, 60);
        if (deviceTable)
        {
            // The device table of the axis height, from the start of MathConstants: a variation index (0, 0).
            Write(24, 322 - 10);
            Write(322, 0);
            Write(324, 0);
            Write(326, 0x8000);
        }

        // MathGlyphInfo: italics corrections at +8, top accent attachments at +22, extended shapes at +36.
        Write(224, 8);
        Write(226, 22);
        Write(228, 36);
        Write(232, 8);
        Write(234, 1);
        Write(236, 40);
        WriteCoverage(240, FontSamples.BoxA);
        Write(246, 8);
        Write(248, 1);
        Write(250, 300);
        WriteCoverage(254, FontSamples.BoxA);
        WriteCoverage(260, FontSamples.BoxC);

        // MathVariants: the minimum overlap, the vertical coverage (B), one vertical construction.
        Write(266, 20);
        Write(268, 12);
        Write(272, 1);
        Write(276, 18);
        WriteCoverage(278, FontSamples.BoxB);

        // MathGlyphConstruction: the assembly at +12, two variants.
        Write(284, 12);
        Write(286, 2);
        Write(288, 3);
        Write(290, 512);
        Write(292, 4);
        Write(294, 1024);

        // GlyphAssembly: the italics correction, two parts.
        Write(296, 7);
        Write(300, 2);
        Write(302, 5);
        Write(306, 50);
        Write(308, 300);
        Write(312, 6);
        Write(314, 50);
        Write(316, 50);
        Write(318, 400);
        Write(320, 1);
        return table;

        void WriteCoverage(int position, int glyph)
        {
            Write(position, 1);
            Write(position + 2, 1);
            Write(position + 4, glyph);
        }
    }

    private static void AssertSameFont(Font expected, Font actual, bool sameGlyphBytes)
    {
        Assert.Equal(expected.Face.TableTags.ToArray(), actual.Face.TableTags.ToArray());
        foreach (var tag in expected.Face.TableTags)
        {
            if (!sameGlyphBytes && tag is FontTags.Glyf or FontTags.Loca)
                continue;

            Assert.True(expected.Face.TryGetTable(tag, out var expectedTable));
            Assert.True(actual.Face.TryGetTable(tag, out var actualTable));
            var expectedBytes = expectedTable.ToArray();
            var actualBytes = actualTable.ToArray();
            if (tag == FontTags.Head)
            {
                // The checksum of the whole file, which depends on how the file is laid out.
                expectedBytes.AsSpan(8, 4).Clear();
                actualBytes.AsSpan(8, 4).Clear();
            }

            Assert.True(expectedBytes.AsSpan().SequenceEqual(actualBytes), $"The '{FontTags.Format(tag)}' table differs");
        }

        Assert.Equal(expected.GlyphCount, actual.GlyphCount);
        for (var glyph = 0; glyph < expected.GlyphCount; glyph++)
        {
            Assert.Equal(expected.Face.GetAdvanceWidth(glyph), actual.Face.GetAdvanceWidth(glyph));
            Assert.Equal(FontTestSupport.GetOutline(expected, glyph), FontTestSupport.GetOutline(actual, glyph));
        }
    }

    [Fact]
    public void AFontCanBeUsedByManyThreads()
    {
        var font = FontTestSupport.Load(FontSamples.Curves());
        var expected = Enumerable.Range(0, font.GlyphCount).Select(glyph => FontTestSupport.GetOutline(font, glyph)).ToArray();

        Parallel.For(0, 64, _ =>
        {
            for (var glyph = 0; glyph < font.GlyphCount; glyph++)
            {
                if (!string.Equals(expected[glyph], FontTestSupport.GetOutline(font, glyph), StringComparison.Ordinal))
                    throw new InvalidOperationException("A glyph was decoded differently by another thread.");
            }
        });
    }

    [Fact]
    public void SystemFontsAreIndexedWithoutLoadingThem()
    {
        using var directory = new TemporaryFontDirectory();
        var bold = FontSamples.Boxes();
        bold.FamilyName = "Meziantou Boxes Bold";
        bold.TypographicFamilyName = "Meziantou Boxes";
        bold.TypographicSubfamilyName = "Bold";
        bold.PostScriptName = "MeziantouBoxes-Bold";
        bold.WeightClass = 700;
        bold.IsBold = true;
        bold.WidthClass = 6;
        bold.ItalicAngle = -12;
        bold.IsMonospaced = true;
        var variable = FontSamples.Curves();
        variable.Axes.Add(new FontAxisDefinition("wght", 100, 400, 900, "Weight"));
        var italic = FontSamples.Boxes();
        italic.SubfamilyName = "Italic";
        italic.IsItalic = true;
        italic.PostScriptName = "MeziantouBoxes-Italic";

        var regularPath = directory.Write("boxes.ttf", FontSamples.Boxes().Build());
        var boldPath = directory.Write(Path.Combine("nested", "deeper", "boxes-bold.otf"), bold.Build());
        var collectionPath = directory.Write("family.TTC", FontBuilder.WriteCollection([variable.BuildTables(), italic.BuildTables()], 2));
        var woff2Path = directory.Write("boxes.woff2", FontWoff2Writer.Write(FontSamples.Curves()));
        directory.Write("notes.txt", "not a font"u8.ToArray());
        directory.Write("boxes.bin", FontSamples.Boxes().Build());
        directory.Write("truncated.ttf", FontSamples.Boxes().Build()[..200]);
        directory.Write("garbage.otf", "neither a font"u8.ToArray());
        directory.Write("empty.ttf", []);

        var collection = SystemFontCollection.Create([directory.Path]);

        Assert.Equal(
            new[] { (regularPath, 0), (collectionPath, 1), (boldPath, 0), (woff2Path, 0), (collectionPath, 0) },
            collection.Fonts.Select(font => (font.FilePath, font.FaceIndex)).ToArray());

        // What the index declares is what the loaded face declares.
        var environment = new PooledFontEnvironment(FontResourceLimits.Default, 1024 * 1024);
        foreach (var descriptor in collection.Fonts)
        {
            var face = FontLoader.Load(File.ReadAllBytes(descriptor.FilePath), environment)[descriptor.FaceIndex];
            Assert.Equal(face.FamilyName, descriptor.FamilyName);
            Assert.Equal(face.SubfamilyName, descriptor.SubfamilyName);
            Assert.Equal(face.PostScriptName, descriptor.PostScriptName);
            Assert.Equal(face.GetName(4), descriptor.FullName);
            Assert.Equal(face.HasOs2, descriptor.HasOs2);
            Assert.Equal(face.Weight, descriptor.Weight);
            Assert.Equal(face.WidthClass, descriptor.WidthClass);
            Assert.Equal(face.Selection, descriptor.Selection);
            Assert.Equal(face.MacStyle, descriptor.MacStyle);
            Assert.Equal(face.IsItalic, descriptor.IsItalic);
            Assert.Equal(face.ItalicAngle, descriptor.ItalicAngle);
            Assert.Equal(face.IsMonospaced, descriptor.IsMonospaced);
            Assert.Equal(face.Axes.ToArray(), descriptor.Axes.ToArray());
            Assert.Equal(face.FamilyName, FontCollection.Load(descriptor.FilePath)[descriptor.FaceIndex].FamilyName);
        }

        var boldDescriptor = collection.Fonts[2];
        Assert.Equal(new[] { "Meziantou Boxes", "Meziantou Boxes Bold" }, boldDescriptor.FamilyNames.ToArray());
        Assert.Equal("Bold", boldDescriptor.SubfamilyName);
        Assert.Equal(700, boldDescriptor.Weight);
        Assert.Equal(6, boldDescriptor.WidthClass);
        Assert.Equal(-12, boldDescriptor.ItalicAngle);
        Assert.True(boldDescriptor.IsMonospaced);
        Assert.False(boldDescriptor.IsItalic);
        Assert.False(boldDescriptor.IsOblique);
        Assert.Equal("Meziantou Boxes Bold Regular", boldDescriptor.FullName);
        Assert.True(collection.Fonts[1].IsItalic);
        Assert.Equal("wght", Encoding.ASCII.GetString(BitConverter.GetBytes(BinaryPrimitives.ReverseEndianness(collection.Fonts[4].Axes[0].Tag))));
        Assert.Contains(regularPath, collection.Fonts[0].ToString());
    }

    [Fact]
    public void TheIndexOfADamagedFontHasTheAxesOfTheLoadedFace()
    {
        using var directory = new TemporaryFontDirectory();
        var tables = FontSamples.Variable().BuildTables();
        var axisCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        Add("valid", tables, 2);
        foreach (var length in new[] { 0, 8, 14, 24, tables["fvar"].Length - 2 })
        {
            Add($"fvar-{length}", With("fvar", tables["fvar"][..length]), 0);
        }

        foreach (var length in new[] { 0, 8, 19, 24 })
        {
            Add($"gvar-{length}", With("gvar", tables["gvar"][..length]), 0);
        }

        // The data of the glyphs is not read before a glyph needs it
        Add("gvar-data", With("gvar", tables["gvar"][..^10]), 2);
        var axes = (byte[])tables["gvar"].Clone();
        axes[5] = 3;
        Add("gvar-axes", With("gvar", axes), 0);
        foreach (var length in new[] { 0, 5, 8, 20, tables["name"].Length / 2 })
        {
            Add($"name-{length}", With("name", tables["name"][..length]), 2);
        }

        var withoutOutlines = With("name", tables["name"]);
        withoutOutlines.Remove("gvar");
        Add("no-gvar", withoutOutlines, 2);

        // Two faces of a collection that differ by this table only are not the same face
        var collectionPath = directory.Write("collection.ttc", FontBuilder.WriteCollection([tables, With("gvar", axes)]));

        var collection = SystemFontCollection.Create([directory.Path]);
        Assert.HasCount(axisCounts.Count + 2, collection.Fonts);
        var environment = new PooledFontEnvironment(FontResourceLimits.Default, 1024 * 1024);
        foreach (var descriptor in collection.Fonts)
        {
            var face = FontLoader.Load(File.ReadAllBytes(descriptor.FilePath), environment)[descriptor.FaceIndex];
            var expected = string.Equals(descriptor.FilePath, collectionPath, StringComparison.Ordinal) ? 2 - (2 * descriptor.FaceIndex) : axisCounts[descriptor.FilePath];
            Assert.HasCount(expected, face.Axes.ToArray());
            Assert.Equal(face.Axes.ToArray(), descriptor.Axes.ToArray());
            Assert.Equal(face.FamilyName, descriptor.FamilyName);
            Assert.Equal(face.SubfamilyName, descriptor.SubfamilyName);
            Assert.Equal(face.PostScriptName, descriptor.PostScriptName);
        }

        void Add(string name, SortedDictionary<string, byte[]> fontTables, int axisCount) => axisCounts[directory.Write(name + ".ttf", FontBuilder.WriteSfnt(fontTables))] = axisCount;

        SortedDictionary<string, byte[]> With(string tag, byte[] table) => new(tables, StringComparer.Ordinal) { [tag] = table };
    }

    [Fact]
    public void SystemFontsAreFoundOnceAndOnlyWhenTheFontCodeLoadsThem()
    {
        using var directory = new TemporaryFontDirectory();
        var path = directory.Write("boxes.ttf", FontSamples.Boxes().Build());

        // A font without outlines nor color glyphs is not loaded by WebPlatform: it is left out.
        var outlineless = FontSamples.Boxes();
        outlineless.OmittedTables.Add("glyf");
        outlineless.OmittedTables.Add("loca");
        directory.Write("outlineless.ttf", outlineless.Build());

        // A collection is left out whole when one of its faces is malformed.
        var collection = FontBuilder.WriteCollection([FontSamples.Boxes().BuildTables(), FontSamples.Curves().BuildTables()]);
        BinaryPrimitives.WriteUInt32BigEndian(collection.AsSpan(16), 0xFFFFFF);
        directory.Write("broken.ttc", collection);

        var fonts = SystemFontCollection.Create([directory.Path, directory.Path + Path.DirectorySeparatorChar, path, Path.Combine(directory.Path, "missing"), ""]);

        Assert.Equal(path, Assert.Single(fonts.Fonts).FilePath);
        Assert.Empty(SystemFontCollection.Create([]).Fonts);
        Assert.Throws<ArgumentNullException>("paths", () => SystemFontCollection.Create(null!));
    }

    [Fact]
    public void TheListsOfTheSystemFontsAreReadOnly()
    {
        using var directory = new TemporaryFontDirectory();
        directory.Write("boxes.ttf", FontSamples.Boxes().Build());
        var fonts = SystemFontCollection.Create([directory.Path]);

        Assert.Throws<NotSupportedException>(() => ((IList<SystemFontDescriptor>)fonts.Fonts)[0] = null!);
        Assert.Throws<NotSupportedException>(() => ((IList<SystemFontDescriptor>)fonts.GetFamily("Meziantou Boxes"))[0] = null!);
        Assert.Throws<NotSupportedException>(() => ((IList<string>)fonts.Fonts[0].FamilyNames)[0] = "");
    }

    [Fact]
    public void SystemFontsBehindLinksAreFoundOnce()
    {
        // Creating a link needs a privilege on Windows
        global::Xunit.Assert.SkipWhen(OperatingSystem.IsWindows(), "The links are created on Unix only");
        using var directory = new TemporaryFontDirectory();
        using var outside = new TemporaryFontDirectory();
        var boxes = directory.Write(Path.Combine("z", "boxes.ttf"), FontSamples.Boxes().Build());
        outside.Write(Path.Combine("sub", "curves.ttf"), FontSamples.Curves().Build());
        var variable = outside.Write("variable.ttf", FontSamples.Variable().Build());

        // Loops: to the directory itself, to its parent, and between two links. A link to a directory and to files that
        // are found by their own path, a link that leads nowhere, and links to what is elsewhere.
        Directory.CreateSymbolicLink(Path.Combine(directory.Path, "a-self"), directory.Path);
        Directory.CreateSymbolicLink(Path.Combine(directory.Path, "z", "parent"), "..");
        Directory.CreateSymbolicLink(Path.Combine(directory.Path, "ping"), "pong");
        Directory.CreateSymbolicLink(Path.Combine(directory.Path, "pong"), "ping");
        Directory.CreateSymbolicLink(Path.Combine(directory.Path, "a-z"), Path.Combine(directory.Path, "z"));
        File.CreateSymbolicLink(Path.Combine(directory.Path, "a-boxes.ttf"), boxes);
        File.CreateSymbolicLink(Path.Combine(directory.Path, "missing.ttf"), "nowhere.ttf");
        Directory.CreateSymbolicLink(Path.Combine(directory.Path, "outside"), Path.Combine(outside.Path, "sub"));
        Directory.CreateSymbolicLink(Path.Combine(directory.Path, "outside-again"), Path.Combine(directory.Path, "outside"));
        File.CreateSymbolicLink(Path.Combine(directory.Path, "variable-1.ttf"), variable);
        File.CreateSymbolicLink(Path.Combine(directory.Path, "variable-2.ttf"), "variable-1.ttf");

        string[] expected = [Path.Combine(directory.Path, "outside", "curves.ttf"), Path.Combine(directory.Path, "variable-1.ttf"), boxes];
        Assert.Equal(expected, GetPaths(directory.Path));
        Assert.Equal(expected, GetPaths(directory.Path, Path.Combine(directory.Path, "a-self"), boxes));

        // A root that is a link is read by its own path, and the roots are read before the links of the other ones
        Assert.Equal([Path.Combine(directory.Path, "outside", "curves.ttf")], GetPaths(Path.Combine(directory.Path, "outside")));
        Assert.Contains(Path.Combine(outside.Path, "sub", "curves.ttf"), GetPaths(directory.Path, outside.Path));
        Assert.HasCount(3, GetPaths(directory.Path, outside.Path));

        static string[] GetPaths(params string[] paths) => [.. SystemFontCollection.Create(paths).Fonts.Select(font => font.FilePath).Order(StringComparer.Ordinal)];
    }

    [Fact]
    public void ADirectoryIsScannedToALimitedDepth()
    {
        using var directory = new TemporaryFontDirectory();
        var nested = "";
        for (var depth = 1; depth <= 18; depth++)
        {
            nested = Path.Combine(nested, "d");
            directory.Write(Path.Combine(nested, "font.ttf"), []);
        }

        Assert.HasCount(16, FontFileFinder.Find([directory.Path]));

        // The deepest directory that is scanned is a path too: what is below it is found, whatever the order of the paths
        var deepest = Path.Combine(directory.Path, Path.Combine([.. Enumerable.Repeat("d", 16)]));
        Assert.HasCount(18, FontFileFinder.Find([directory.Path, deepest]));
        Assert.HasCount(18, FontFileFinder.Find([deepest, directory.Path]));
    }

    [Fact]
    public void ASystemFontThatCannotBeReadIsReadAgain()
    {
        using var directory = new TemporaryFontDirectory();
        var path = directory.Write("boxes.ttf", FontSamples.Boxes().Build());
        var fonts = SystemFontCollection.Create([directory.Path]);
        var font = Assert.Single(fonts.Fonts);

        // The file is locked, or removed for a moment
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.False(font.Covers(new Rune('A')));
            Assert.False(font.TryCovers(new Rune('A'), out var isCovered));
            Assert.False(isCovered);
        }

        Assert.Null(font.Coverage);
        File.Move(path, path + ".moved");
        Assert.False(font.Covers(new Rune('A')));
        Assert.Equal(0, fonts.CoverageCache.ReadCount);

        File.Move(path + ".moved", path);
        Assert.True(font.Covers(new Rune('A')));
        Assert.True(font.Covers(new Rune('B')));
        Assert.True(font.TryCovers(new Rune('A'), out var hasGlyph));
        Assert.True(hasGlyph);
        Assert.True(font.TryCovers(new Rune(0x4E00), out hasGlyph));
        Assert.False(hasGlyph);
        Assert.Equal(1, fonts.CoverageCache.ReadCount);
    }

    [Fact]
    public void SystemFontsWhoseOnlyGlyphsAreSvgAreLeftOut()
    {
        using var directory = new TemporaryFontDirectory();
        directory.Write("glyf.ttf", FontSamples.Boxes().Build());
        directory.Write("cff.otf", FontSamples.Charstrings().Build());
        directory.Write("colr.ttf", FontSamples.ColorBoxes().Build());

        var sbix = FontSamples.BitmapBoxes();
        sbix.OmittedTables.Add("glyf");
        sbix.OmittedTables.Add("loca");
        directory.Write("sbix.ttf", sbix.Build());

        var cbdt = FontSamples.BitmapBoxes(useColorBitmapTables: true);
        cbdt.OmittedTables.Add("glyf");
        cbdt.OmittedTables.Add("loca");
        directory.Write("cbdt.ttf", cbdt.Build());

        // The library does not draw the glyphs of an SVG table: a face that has no other glyphs cannot be used.
        var svg = FontSamples.Boxes();
        svg.OmittedTables.Add("glyf");
        svg.OmittedTables.Add("loca");
        svg.RawTables["SVG "] = [0, 0, 0, 0, 0, 10, 0, 0, 0, 0, 0, 0];
        directory.Write("svg.ttf", svg.Build());

        var withOutlines = FontSamples.Boxes();
        withOutlines.RawTables["SVG "] = [0, 0, 0, 0, 0, 10, 0, 0, 0, 0, 0, 0];
        directory.Write("svg-and-glyf.ttf", withOutlines.Build());

        var fonts = SystemFontCollection.Create([directory.Path]);

        Assert.Equal(
            new[] { "cbdt.ttf", "cff.otf", "colr.ttf", "glyf.ttf", "sbix.ttf", "svg-and-glyf.ttf" },
            fonts.Fonts.Select(font => Path.GetFileName(font.FilePath)).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void SystemFontsAreFoundByAnyFamilyNameAndByTheirFullOrPostScriptName()
    {
        using var directory = new TemporaryFontDirectory();
        var light = FontSamples.Boxes();
        light.FamilyName = "Meziantou Boxes Light";
        light.TypographicFamilyName = "Meziantou Boxes";
        light.TypographicSubfamilyName = "Light";
        light.WeightClass = 300;
        light.PostScriptName = "MeziantouBoxes-Light";
        light.RawTables["name"] = WriteNameTable(
            (3, 1, 0x0409, 1, "Meziantou Boxes Light"),
            (3, 1, 0x0409, 2, "Regular"),
            (3, 1, 0x0409, 4, "Meziantou Boxes Light"),
            (3, 1, 0x0409, 6, "MeziantouBoxes-Light"),
            (3, 1, 0x0409, 16, "Meziantou Boxes"),
            (3, 1, 0x040C, 16, "Boîtes Meziantou"),
            (3, 1, 0x0409, 17, "Light"));
        directory.Write("light.ttf", light.Build());
        directory.Write("regular.ttf", FontSamples.Boxes().Build());
        directory.Write("curves.ttf", FontSamples.Curves().Build());

        var fonts = SystemFontCollection.Create([directory.Path]);

        Assert.Equal(new[] { "Light", "Regular" }, fonts.GetFamily("Meziantou Boxes").Select(font => font.SubfamilyName).ToArray());
        Assert.Equal(new[] { "Light", "Regular" }, fonts.GetFamily("MEZIANTOU BOXES").Select(font => font.SubfamilyName).ToArray());
        Assert.Equal("Light", Assert.Single(fonts.GetFamily("boÎtes meziantou")).SubfamilyName);
        Assert.Equal("Light", Assert.Single(fonts.GetFamily("Meziantou Boxes Light")).SubfamilyName);
        Assert.Empty(fonts.GetFamily("Meziantou"));
        Assert.Equal("Meziantou Curves", Assert.Single(fonts.GetFamily("Meziantou Curves")).FamilyName);

        Assert.Equal("Light", fonts.FindByName("meziantou boxes light")?.SubfamilyName);
        Assert.Equal("Light", fonts.FindByName("MeziantouBoxes-Light")?.SubfamilyName);
        Assert.Equal("Regular", fonts.FindByName("Meziantou Boxes Regular")?.SubfamilyName);
        Assert.Null(fonts.FindByName("Meziantou Boxes"));
        Assert.Throws<ArgumentNullException>("familyName", () => fonts.GetFamily(null!));
        Assert.Throws<ArgumentNullException>("name", () => fonts.FindByName(null!));
    }

    [Fact]
    public void SystemFontsAreMatchedByWidthThenStyleThenWeight()
    {
        using var directory = new TemporaryFontDirectory();
        directory.Write("light.ttf", CreateStyledBoxes("Light", weight: 300).Build());
        directory.Write("medium.ttf", CreateStyledBoxes("Medium", weight: 500).Build());
        directory.Write("bold.ttf", CreateStyledBoxes("Bold", weight: 700).Build());
        directory.Write("italic.ttf", CreateStyledBoxes("Italic", weight: 400, italic: true).Build());
        directory.Write("oblique.ttf", SetObliqueBit(CreateStyledBoxes("Oblique", weight: 400).Build()));
        directory.Write("condensed.ttf", CreateStyledBoxes("Condensed", weight: 400, widthClass: 3).Build());

        var variable = CreateStyledBoxes("Variable", weight: 400, family: "Meziantou Variable");
        variable.Axes.Add(new FontAxisDefinition("wght", 100, 400, 600, "Weight"));
        directory.Write("variable.ttf", variable.Build());
        directory.Write("upright.ttf", CreateStyledBoxes("Upright", weight: 400, family: "Meziantou Upright").Build());
        directory.Write("slanted.ttf", SetObliqueBit(CreateStyledBoxes("Slanted", weight: 400, family: "Meziantou Slanted").Build()));

        var fonts = SystemFontCollection.Create([directory.Path]);

        Assert.Equal("Medium", fonts.Match("Meziantou Boxes")?.SubfamilyName);
        Assert.Equal("Medium", fonts.Match("Meziantou Boxes", 450)?.SubfamilyName);
        Assert.Equal("Bold", fonts.Match("Meziantou Boxes", 600)?.SubfamilyName);
        Assert.Equal("Bold", fonts.Match("Meziantou Boxes", 900)?.SubfamilyName);
        Assert.Equal("Light", fonts.Match("Meziantou Boxes", 300)?.SubfamilyName);
        Assert.Equal("Light", fonts.Match("Meziantou Boxes", 100)?.SubfamilyName);
        Assert.Equal("Bold", fonts.Match("Meziantou Boxes", 550)?.SubfamilyName);
        Assert.Equal("Italic", fonts.Match("meziantou boxes", 700, isItalic: true)?.SubfamilyName);
        Assert.Equal("Variable", fonts.Match("Meziantou Variable", 550)?.SubfamilyName);
        Assert.Equal("Variable", fonts.Match("Meziantou Variable", 1000, isItalic: true)?.SubfamilyName);
        Assert.Equal("Upright", fonts.Match("Meziantou Upright", isItalic: true)?.SubfamilyName);
        Assert.Equal("Slanted", fonts.Match("Meziantou Slanted")?.SubfamilyName);
        Assert.Null(fonts.Match("Meziantou Unknown"));

        directory.Write(Path.Combine("more", "slanted.ttf"), SetObliqueBit(CreateStyledBoxes("Oblique", weight: 400, family: "Meziantou Upright").Build()));
        var withOblique = SystemFontCollection.Create([directory.Path]);
        Assert.Equal("Oblique", withOblique.Match("Meziantou Upright", isItalic: true)?.SubfamilyName);
        Assert.Equal("Upright", withOblique.Match("Meziantou Upright")?.SubfamilyName);

        Assert.Throws<ArgumentNullException>("familyName", () => fonts.Match(null!));
        Assert.Throws<ArgumentOutOfRangeException>("weight", () => fonts.Match("Meziantou Boxes", 0));
        Assert.Throws<ArgumentOutOfRangeException>("weight", () => fonts.Match("Meziantou Boxes", 1001));

        static FontBuilder CreateStyledBoxes(string subfamily, int weight, bool italic = false, int widthClass = 5, string family = "Meziantou Boxes")
        {
            var builder = FontSamples.Boxes();
            builder.FamilyName = family + " " + subfamily;
            builder.TypographicFamilyName = family;
            builder.TypographicSubfamilyName = subfamily;
            builder.PostScriptName = null;
            builder.WeightClass = weight;
            builder.IsItalic = italic;
            builder.WidthClass = widthClass;
            return builder;
        }

        // Bit 9 of OS/2.fsSelection: the face is oblique.
        static byte[] SetObliqueBit(byte[] font)
        {
            var tableCount = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4));
            for (var i = 0; i < tableCount; i++)
            {
                var record = font.AsSpan(12 + (i * 16), 16);
                if (record[..4].SequenceEqual("OS/2"u8))
                {
                    var selection = font.AsSpan((int)BinaryPrimitives.ReadUInt32BigEndian(record[8..]) + 62, 2);
                    BinaryPrimitives.WriteUInt16BigEndian(selection, (ushort)(BinaryPrimitives.ReadUInt16BigEndian(selection) | 0x0200));
                }
            }

            return font;
        }
    }

    [Fact]
    public void TheCharactersOfASystemFontAreReadFromItsFileWhenTheyAreFirstAskedFor()
    {
        using var directory = new TemporaryFontDirectory();
        var italic = FontSamples.Boxes();
        italic.SubfamilyName = "Italic";
        italic.IsItalic = true;
        italic.CharacterMap[0x1F600] = FontSamples.BoxA;
        var curves = FontSamples.Curves();
        curves.CmapFormats = FontCmapFormats.Format12;
        directory.Write("boxes.ttf", FontSamples.Boxes().Build());
        directory.Write("family.ttc", FontBuilder.WriteCollection([FontSamples.Curves().BuildTables(), italic.BuildTables()], 2));
        directory.Write("curves.woff2", FontWoff2Writer.Write(curves));

        // A character map whose number of subtables goes past the end of the table: the scan does not read it.
        var broken = FontSamples.Boxes();
        broken.FamilyName = "Meziantou Broken";
        broken.PostScriptName = null;
        directory.Write("broken.ttf", FontTestSupport.PatchTable(broken.Build(), "cmap", table => BinaryPrimitives.WriteUInt16BigEndian(table[2..], 0xFFFF)));

        var fonts = SystemFontCollection.Create([directory.Path]);
        Assert.HasCount(5, fonts.Fonts);
        Assert.Equal(0, fonts.CoverageCache.ReadCount);
        Assert.All(fonts.Fonts, font => Assert.Null(font.Coverage));

        // Only the face that is asked for is read, once.
        var boxes = fonts.Fonts.Single(font => font.FamilyName == "Meziantou Boxes" && !font.IsItalic);
        Assert.True(boxes.Covers(new Rune('A')));
        Assert.False(boxes.Covers(new Rune('Z')));
        Assert.Equal(1, fonts.CoverageCache.ReadCount);
        Assert.All(fonts.Fonts.Where(font => !ReferenceEquals(font, boxes)), font => Assert.Null(font.Coverage));

        // The characters are those the loaded face maps to a glyph, for every character of Unicode.
        var environment = new PooledFontEnvironment(FontResourceLimits.Default, 1024 * 1024);
        foreach (var descriptor in fonts.Fonts.Where(font => font.FamilyName != "Meziantou Broken"))
        {
            var face = FontLoader.Load(File.ReadAllBytes(descriptor.FilePath), environment)[descriptor.FaceIndex];
            for (var codePoint = 0; codePoint <= 0x10FFFF; codePoint++)
            {
                if (Rune.IsValid(codePoint) && descriptor.Covers(new Rune(codePoint)) != (face.MapCodePoint(codePoint) != 0))
                    Assert.Fail($"{descriptor}: U+{codePoint:X4}");
            }
        }

        Assert.True(fonts.Fonts.Single(font => font.IsItalic).Covers(new Rune(0x1F600)));

        // A face whose character map cannot be read has no character, and is read once.
        var brokenFace = fonts.Fonts.Single(font => font.FamilyName == "Meziantou Broken");
        var reads = fonts.CoverageCache.ReadCount;
        Assert.False(brokenFace.Covers(new Rune('A')));
        Assert.False(brokenFace.Covers(new Rune('B')));
        Assert.Equal(reads + 1, fonts.CoverageCache.ReadCount);

        // A file that was removed since the scan has no character either.
        var removed = SystemFontCollection.Create([directory.Path]);
        File.Delete(boxes.FilePath);
        Assert.False(removed.Fonts.Single(font => font.FilePath == boxes.FilePath).Covers(new Rune('A')));
    }

    [Fact]
    public void TheCharactersOfTheSystemFontsAreKeptWithinABudget()
    {
        using var directory = new TemporaryFontDirectory();
        directory.Write("boxes.ttf", FontSamples.Boxes().Build());
        directory.Write("curves.ttf", FontSamples.Curves().Build());

        // A budget of one byte keeps the coverage that was read last, and drops the others.
        var fonts = SystemFontCollection.Create([directory.Path], coverageBudget: 1);
        var (boxes, curves) = (fonts.Fonts[0], fonts.Fonts[1]);
        Assert.True(boxes.Covers(new Rune('A')));
        Assert.NotNull(boxes.Coverage);
        Assert.True(curves.Covers(new Rune('O')));
        Assert.Null(boxes.Coverage);
        Assert.Equal(curves.Coverage!.Size, fonts.CoverageCache.Size);

        // A dropped coverage is read again.
        Assert.True(boxes.Covers(new Rune('A')));
        Assert.Equal(3, fonts.CoverageCache.ReadCount);
        Assert.Null(curves.Coverage);

        // The default budget keeps both.
        var unbounded = SystemFontCollection.Create([directory.Path]);
        Assert.True(unbounded.Fonts[0].Covers(new Rune('A')));
        Assert.True(unbounded.Fonts[1].Covers(new Rune('O')));
        Assert.NotNull(unbounded.Fonts[0].Coverage);
        Assert.Equal(unbounded.Fonts[0].Coverage!.Size + unbounded.Fonts[1].Coverage!.Size, unbounded.CoverageCache.Size);
    }

    [Fact]
    public void TheFacesOfACollectionThatShareTheirTablesAreReadOnce()
    {
        using var directory = new TemporaryFontDirectory();

        // 1,024 faces of one directory, and 1,024 directories of the same tables: one face, read once, shared.
        foreach (var sharedDirectory in new[] { true, false })
        {
            var faces = SystemFontCollection.Create([directory.Write(sharedDirectory ? "directory.ttc" : "tables.ttc", WriteOverlappingCollection(1024, sharedDirectory, nameStep: 0))]).Fonts;
            Assert.HasCount(1024, faces);
            Assert.Equal(Enumerable.Range(0, 1024), faces.Select(face => face.FaceIndex).Order());
            Assert.All(faces, face => Assert.Equal(("Meziantou Boxes", "Regular"), (face.FamilyName, face.SubfamilyName)));
            Assert.All(faces, face => Assert.Same(faces[0].FamilyNames, face.FamilyNames));
        }

        // Name tables that overlap: 4 of them are read, 64 of them would read 30 MiB of a file of 1 MiB, which is left out.
        Assert.HasCount(4, SystemFontCollection.Create([directory.Write("four.ttc", WriteOverlappingCollection(4, sharedDirectory: false, nameStep: 16 * 1024))]).Fonts);
        Assert.Empty(SystemFontCollection.Create([directory.Write("overlapping.ttc", WriteOverlappingCollection(64, sharedDirectory: false, nameStep: 16 * 1024))]).Fonts);
    }

    [Fact]
    public void AnInstalledFontIsLoadedInOneCall()
    {
        using var directory = new TemporaryFontDirectory();
        var bold = FontSamples.Boxes();
        bold.SubfamilyName = "Bold";
        bold.PostScriptName = "MeziantouBoxes-Bold";
        bold.WeightClass = 700;
        bold.IsBold = true;
        var collectionPath = directory.Write("boxes.ttc", FontBuilder.WriteCollection([FontSamples.Boxes().BuildTables(), bold.BuildTables()]));

        var variable = FontSamples.Curves();
        variable.Axes.Add(new FontAxisDefinition("wght", 100, 400, 900, "Weight"));
        variable.Axes.Add(new FontAxisDefinition("slnt", -20, 0, 0, "Slant"));
        var variablePath = directory.Write("curves.ttf", variable.Build());
        var fonts = SystemFontCollection.Create([directory.Path]);

        // The face of the family closest to the style; the faces of a collection share the bytes of its file.
        var regular = Font.LoadInstalled("Meziantou Boxes", fonts: fonts);
        var boldFont = Font.LoadInstalled("meziantou boxes", weight: 800, fonts: fonts);
        Assert.NotNull(regular);
        Assert.NotNull(boldFont);
        Assert.Equal(("Regular", 400), (regular.SubfamilyName, regular.Weight));
        Assert.Equal(("Bold", 700), (boldFont.SubfamilyName, boldFont.Weight));
        Assert.Same(regular.Face.Data.RawBytes, boldFont.Face.Data.RawBytes);

        // A face loaded again is the same font; with other options, it is read again.
        var descriptor = fonts.Fonts.Single(font => font.FilePath == collectionPath && font.FaceIndex == 1);
        Assert.Same(boldFont, Font.Load(descriptor));
        Assert.Same(boldFont, Font.Load(descriptor, FontLoadOptions.Default));
        var other = Font.Load(descriptor, new FontLoadOptions { UseEmbeddedBitmaps = true });
        Assert.NotSame(boldFont, other);
        Assert.Equal("Bold", other.SubfamilyName);

        // A variable font is loaded at the instance of the style, within the range of its axes.
        var variableFont = Font.LoadInstalled("Meziantou Curves", weight: 700, fonts: fonts);
        Assert.NotNull(variableFont);
        Assert.Equal(700, variableFont.Weight);
        Assert.Equal([new FontVariationSetting("wght", 700), new FontVariationSetting("slnt", 0)], variableFont.Variations.ToArray());
        Assert.Equal(900, Font.LoadInstalled("Meziantou Curves", weight: 1000, fonts: fonts)?.Weight);
        Assert.Equal([new FontVariationSetting("wght", 400), new FontVariationSetting("slnt", -14)], Font.LoadInstalled("Meziantou Curves", isItalic: true, fonts: fonts)?.Variations.ToArray());

        // Loading the face itself gives its default instance.
        Assert.Equal(variablePath, fonts.Match("Meziantou Curves")?.FilePath);
        Assert.Equal(400, Font.Load(fonts.Match("Meziantou Curves")!).Weight);

        // A family that is not installed is not replaced by another one.
        Assert.Null(Font.LoadInstalled("Meziantou Missing", fonts: fonts));
        Assert.Throws<ArgumentNullException>("familyName", () => Font.LoadInstalled(null!, fonts: fonts));
        Assert.Throws<ArgumentOutOfRangeException>("weight", () => Font.LoadInstalled("Meziantou Boxes", weight: 0, fonts: fonts));
        Assert.Throws<ArgumentNullException>("face", () => Font.Load((SystemFontDescriptor)null!));

        // A file removed since the scan fails to load.
        var curves = fonts.Match("Meziantou Curves")!;
        File.Delete(variablePath);
        Assert.ThrowsAny<IOException>(() => Font.Load(curves, new FontLoadOptions()));
    }

    [Fact]
    public void TheFontDirectoriesOfFontconfigAreReadFromItsConfiguration()
    {
        using var directory = new TemporaryFontDirectory();
        var configFile = directory.Write("fonts.conf", Encoding.UTF8.GetBytes("""
            <?xml version="1.0"?>
            <!DOCTYPE fontconfig SYSTEM "urn:fontconfig:fonts.dtd">
            <fontconfig>
              <dir>/usr/share/fonts</dir>
              <dir prefix="xdg">fonts</dir>
              <dir>~/.fonts</dir>
              <dir prefix="relative">local-fonts</dir>
              <dir>  </dir>
              <match target="pattern"><edit name="family"><string>sans-serif</string></edit></match>
              <include ignore_missing="yes">conf.d</include>
              <include ignore_missing="yes">missing.conf</include>
              <include ignore_missing="yes" prefix="xdg">fontconfig/fonts.conf</include>
            </fontconfig>
            """));
        directory.Write(Path.Combine("conf.d", "20-second.conf"), "<fontconfig><dir>/second</dir></fontconfig>"u8.ToArray());
        directory.Write(Path.Combine("conf.d", "10-first.conf"), "<fontconfig><dir>/first</dir><include>../fonts.conf</include></fontconfig>"u8.ToArray());
        directory.Write(Path.Combine("conf.d", "30-malformed.conf"), "<fontconfig><dir>/third</dir><dir>"u8.ToArray());
        directory.Write(Path.Combine("conf.d", "README"), "<fontconfig><dir>/readme</dir></fontconfig>"u8.ToArray());
        directory.Write(Path.Combine("conf.d", "not-numbered.conf"), "<fontconfig><dir>/not-numbered</dir></fontconfig>"u8.ToArray());
        directory.Write(Path.Combine("config", "fontconfig", "fonts.conf"), "<fontconfig><dir>/user</dir></fontconfig>"u8.ToArray());

        var variables = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["FONTCONFIG_FILE"] = configFile,
            ["XDG_DATA_HOME"] = "/xdg/data",
            ["XDG_CONFIG_HOME"] = Path.Combine(directory.Path, "config"),
        };

        var directories = FontConfigFile.ReadDirectories(name => variables.GetValueOrDefault(name), "/home/user");

        Assert.Equal(
            new[]
            {
                Path.GetFullPath("/usr/share/fonts"),
                Path.GetFullPath("/xdg/data/fonts"),
                Path.GetFullPath("/home/user/.fonts"),
                Path.Combine(directory.Path, "local-fonts"),
                Path.GetFullPath("/first"),
                Path.GetFullPath("/second"),
                Path.GetFullPath("/third"),
                Path.GetFullPath("/user"),
            },
            directories.ToArray());

        // Without a home directory, the paths from it are ignored and the XDG directories have no default.
        variables.Remove("XDG_DATA_HOME");
        Assert.Equal(new[] { Path.GetFullPath("/usr/share/fonts"), Path.Combine(directory.Path, "local-fonts") }, FontConfigFile.ReadDirectories(name => variables.GetValueOrDefault(name), home: null).Take(2).ToArray());

        // The configuration is fonts.conf in $FONTCONFIG_PATH; reset-dirs removes the directories declared before it.
        variables.Remove("FONTCONFIG_FILE");
        var resetDirectory = Path.Combine(directory.Path, "reset");
        directory.Write(Path.Combine("reset", "fonts.conf"), "<fontconfig><dir>/before</dir><reset-dirs /><dir>/after</dir></fontconfig>"u8.ToArray());
        variables["FONTCONFIG_PATH"] = resetDirectory;
        Assert.Equal(new[] { Path.GetFullPath("/after") }, FontConfigFile.ReadDirectories(name => variables.GetValueOrDefault(name), "/home/user").ToArray());

        variables["FONTCONFIG_FILE"] = Path.Combine(directory.Path, "missing.conf");
        Assert.Empty(FontConfigFile.ReadDirectories(name => variables.GetValueOrDefault(name), "/home/user"));
    }

    [Fact]
    public void TheFontsInstalledOnTheMachineAreFound()
    {
        var directories = SystemFontDirectories.GetDefault(Environment.GetEnvironmentVariable);
        Assert.NotEmpty(directories);

        var fonts = SystemFontCollection.Default;
        Assert.Same(fonts, SystemFontCollection.Default);

        // The machines of the continuous integration may have no font on Linux.
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
        {
            Assert.NotEmpty(fonts.Fonts);
        }

        foreach (var descriptor in fonts.Fonts.Take(10))
        {
            Assert.Equal(descriptor.FamilyName, FontCollection.Load(descriptor.FilePath)[descriptor.FaceIndex].FamilyName);
        }

        // A font every machine of a platform has is loaded in one call; on Linux, the first family of the machine.
        var family = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? "Arial" : fonts.Fonts.FirstOrDefault(font => font.FamilyName.Length > 0)?.FamilyName;
        if (family is not null)
        {
            var font = Font.LoadInstalled(family, weight: 700);
            Assert.NotNull(font);
            Assert.Equal(family, font.FamilyName, StringComparer.OrdinalIgnoreCase);
            Assert.Same(font, Font.LoadInstalled(family, weight: 700));
        }

        Assert.Null(Font.LoadInstalled("Meziantou Framework Missing Family"));

        // The fallback of a stack to the installed fonts works on the fonts of the machine.
        var stack = new FontStack(FontTestSupport.Load(FontSamples.Boxes())).WithInstalledFallback();
        Assert.True(stack.HasInstalledFallback);
        Assert.True(TextLayout.Create("A \u4E00 \u2605 \U0001F600", new TextStyle(stack, 16)).Width > 0);
    }

    [Fact]
    public void AnAfmFileGivesTheGlobalMetricsOfTheFont()
    {
        // Every global key of section 7.1, comments, keys the reader does not know, tabs, and the three line endings.
        var text = string.Join("\n",
            "StartFontMetrics 4.1",
            "Comment A comment\tkeeps its tabs",
            "FontName\tSample-Bold",
            "FullName Sample Bold  Condensed ",
            "FamilyName Sample",
            "Weight Bold",
            "Version 001.002",
            "Notice Copyright (c) Sample",
            "EncodingScheme AdobeStandardEncoding",
            "CharacterSet ExtendedRoman",
            "MappingScheme 3",
            "EscChar 255",
            "Characters 2",
            "IsBaseFont false",
            "IsCIDFont true",
            "FontBBox -166 -225.5 1000 931",
            "CapHeight 718",
            "XHeight 523.25",
            "Ascender 718",
            "Descender -207",
            "StdHW 76",
            "StdVW 88",
            "ItalicAngle -12.5",
            "IsFixedPitch false",
            "UnderlinePosition -100",
            "UnderlineThickness 50",
            "userKey 1 2 3",
            "FutureKey with values",
            "",
            "   \t ",
            "EndFontMetrics").Replace("Characters 2\n", "Characters 2\r\n", StringComparison.Ordinal).Replace("XHeight 523.25\n", "XHeight 523.25\r", StringComparison.Ordinal);

        var metrics = AfmFontMetrics.Parse(text);

        Assert.Equal("4.1", metrics.FormatVersion);
        Assert.Equal("Sample-Bold", metrics.FontName);
        Assert.Equal("Sample Bold  Condensed", metrics.FullName);
        Assert.Equal("Sample", metrics.FamilyName);
        Assert.Equal("Bold", metrics.Weight);
        Assert.Equal("001.002", metrics.Version);
        Assert.Equal("Copyright (c) Sample", metrics.Notice);
        Assert.Equal("AdobeStandardEncoding", metrics.EncodingScheme);
        Assert.Equal("ExtendedRoman", metrics.CharacterSet);
        Assert.Equal(["A comment\tkeeps its tabs"], metrics.Comments);
        Assert.Equal(3, metrics.MappingScheme);
        Assert.Equal(255, metrics.EscChar);
        Assert.Equal(2, metrics.CharacterCount);
        Assert.False(metrics.IsBaseFont);
        Assert.True(metrics.IsCIDFont);
        Assert.Equal(new AfmBox(-166, -225.5, 1000, 931), metrics.FontBBox);
        Assert.Equal(718, metrics.CapHeight);
        Assert.Equal(523.25, metrics.XHeight);
        Assert.Equal(718, metrics.Ascender);
        Assert.Equal(-207, metrics.Descender);
        Assert.Equal(76, metrics.StdHW);
        Assert.Equal(88, metrics.StdVW);
        Assert.Null(metrics.VVector);
        Assert.False(metrics.IsFixedV);

        // Outside StartDirection, the metrics are those of direction 0 (MetricsSets 0 is implied).
        Assert.Equal(0, metrics.MetricsSets);
        Assert.NotNull(metrics.Horizontal);
        Assert.Equal(-12.5, metrics.Horizontal.ItalicAngle);
        Assert.Equal(-100, metrics.Horizontal.UnderlinePosition);
        Assert.Equal(50, metrics.Horizontal.UnderlineThickness);
        Assert.Null(metrics.Horizontal.CharWidth);
        Assert.False(metrics.Horizontal.IsFixedPitch);
        Assert.Null(metrics.Vertical);
        Assert.Empty(metrics.CharacterMetrics);
        Assert.Empty(metrics.KerningPairs);
        Assert.Empty(metrics.TrackKerning);
        Assert.Empty(metrics.Composites);

        // A file without the optional keys.
        var minimal = AfmFontMetrics.Parse("StartFontMetrics 2.0\nEndFontMetrics");
        Assert.Equal("2.0", minimal.FormatVersion);
        Assert.Null(minimal.FontName);
        Assert.Null(minimal.FontBBox);
        Assert.True(minimal.IsBaseFont);
        Assert.Empty(minimal.Comments);
        Assert.NotNull(minimal.Horizontal);
        Assert.Null(minimal.Horizontal.ItalicAngle);
    }

    [Fact]
    public void AnAfmFileIsReadFromItsBytes()
    {
        // The notices of some files have characters of ISO-8859-1; a byte order mark is skipped, and what follows
        // EndFontMetrics is ignored (some files end with an end-of-file character).
        byte[] data = [0xEF, 0xBB, 0xBF, .. "StartFontMetrics 4.1\r\nNotice Caf"u8, 0xE9, .. "\r\nEndFontMetrics\r\n\u001A"u8];

        var metrics = AfmFontMetrics.Load(data);

        Assert.Equal("Café", metrics.Notice);
    }

    [Fact]
    public async Task AnAfmFileIsBoundedByTheLimits()
    {
        var data = "StartFontMetrics 4.1\nFontName Sample\nEndFontMetrics\n"u8.ToArray();
        var exact = new FontResourceLimits { MaxEncodedBytes = data.Length };
        var smaller = new FontResourceLimits { MaxEncodedBytes = data.Length - 1 };

        Assert.Equal("Sample", AfmFontMetrics.Load(data, exact).FontName);
        var exception = Assert.Throws<FontResourceLimitException>(() => AfmFontMetrics.Load(data, smaller));
        Assert.Equal(FontResourceLimitKind.EncodedBytes, exception.Kind);
        Assert.Equal(data.Length - 1, exception.Limit);
        Assert.Equal(data.Length, exception.Requested);

        using (var stream = new MemoryStream(data))
        {
            Assert.Equal("Sample", AfmFontMetrics.Load(stream, exact).FontName);
        }

        using (var stream = new MemoryStream(data))
        {
            Assert.Equal(FontResourceLimitKind.EncodedBytes, Assert.Throws<FontResourceLimitException>(() => AfmFontMetrics.Load(stream, smaller)).Kind);
        }

        using (var stream = CreateNonSeekableStream(data))
        {
            Assert.Equal("Sample", AfmFontMetrics.Load(stream, exact).FontName);
        }

        using (var stream = CreateNonSeekableStream(data))
        {
            Assert.Equal(FontResourceLimitKind.EncodedBytes, Assert.Throws<FontResourceLimitException>(() => AfmFontMetrics.Load(stream, smaller)).Kind);
        }

        using (var stream = CreateNonSeekableStream(data))
        {
            Assert.Equal("Sample", (await AfmFontMetrics.LoadAsync(stream, exact, TestContext.Current.CancellationToken)).FontName);
        }

        using (var stream = CreateNonSeekableStream(data))
        {
            Assert.Equal(FontResourceLimitKind.EncodedBytes, (await Assert.Throws<FontResourceLimitException>(async () => { await AfmFontMetrics.LoadAsync(stream, smaller, TestContext.Current.CancellationToken); })).Kind);
        }
    }

    [Fact]
    public void AnAfmFileGivesTheMetricsOfItsCharacters()
    {
        var metrics = AfmFontMetrics.Parse("""
            StartFontMetrics 4.1
            StartDirection 0
            CharWidth 600 0
            EndDirection
            StartCharMetrics 7
            C 102 ; WX 333 ; N f ; B 20 0 383 682 ; L i fi ; L l fl ;
            C 32;WX 250;N space;B 0 0 0 0;
            N fi ; C -1 ; W0X 556 ; B 31 0 521 683.5 ;
            CH <84AF> ; W 1000 -20 ; W1 0 -1000 ; VV 500 880 ; N kanji ;
            C 65 ; WY 10 ; W1X 5 ; W1Y -900 ; N A ;
            C 66 ; N f ; userKey value ;
            C 67 ; N fixed ;
            userLine without code
            EndCharMetrics
            EndFontMetrics
            """);

        Assert.HasCount(7, metrics.CharacterMetrics);
        var f = metrics.CharacterMetrics[0];
        Assert.Equal(102, f.Code);
        Assert.Equal("f", f.Name);
        Assert.Equal(new AfmVector(333, 0), f.Width);
        Assert.Null(f.VerticalWidth);
        Assert.Null(f.VVector);
        Assert.Equal(new AfmBox(20, 0, 383, 682), f.BoundingBox);
        Assert.Equal([new AfmLigature("i", "fi"), new AfmLigature("l", "fl")], f.Ligatures);

        var space = metrics.GetCharacter("space");
        Assert.NotNull(space);
        Assert.Equal(32, space.Code);
        Assert.Equal(new AfmVector(250, 0), space.Width);
        Assert.Equal(new AfmBox(0, 0, 0, 0), space.BoundingBox);
        Assert.Empty(space.Ligatures);

        // An unencoded character has the code -1, and is found by its name only.
        var ligature = metrics.GetCharacter("fi");
        Assert.NotNull(ligature);
        Assert.Equal(-1, ligature.Code);
        Assert.Equal(new AfmVector(556, 0), ligature.Width);
        Assert.Equal(new AfmBox(31, 0, 521, 683.5), ligature.BoundingBox);
        Assert.Null(metrics.GetCharacterByCode(-1));

        var kanji = metrics.GetCharacterByCode(0x84AF);
        Assert.NotNull(kanji);
        Assert.Equal("kanji", kanji.Name);
        Assert.Equal(new AfmVector(1000, -20), kanji.Width);
        Assert.Equal(new AfmVector(0, -1000), kanji.VerticalWidth);
        Assert.Equal(new AfmVector(500, 880), kanji.VVector);

        var a = metrics.GetCharacterByCode(65);
        Assert.NotNull(a);
        Assert.Equal(new AfmVector(0, 10), a.Width);
        Assert.Equal(new AfmVector(5, -900), a.VerticalWidth);
        Assert.Null(a.BoundingBox);

        // A name that two characters have is the one of the first character; both are in the list.
        Assert.Same(f, metrics.GetCharacter("f"));
        Assert.Equal(66, metrics.CharacterMetrics[5].Code);
        Assert.Same(metrics.CharacterMetrics[5], metrics.GetCharacterByCode(66));
        Assert.Null(metrics.GetCharacter("missing"));
        Assert.Null(metrics.GetCharacterByCode(1));

        // A character without width has the width of its direction.
        Assert.Null(metrics.CharacterMetrics[6].Width);
        Assert.Equal(new AfmVector(600, 0), metrics.GetWidth("fixed"));
        Assert.Equal(new AfmVector(333, 0), metrics.GetWidth(f));
        Assert.Null(metrics.GetWidth("missing"));
        Assert.Null(metrics.GetVerticalWidth("fixed"));
        Assert.Equal(new AfmVector(0, -1000), metrics.GetVerticalWidth(kanji));
        Assert.True(metrics.Horizontal?.IsFixedPitch);
    }

    [Fact]
    public void AnAfmFileDescribesItsWritingDirections()
    {
        var both = AfmFontMetrics.Parse("""
            StartFontMetrics 4.1
            MetricsSets 2
            VVector 500 880
            StartDirection 0
            ItalicAngle -12
            UnderlinePosition -100
            EndDirection
            StartDirection 1
            CharWidth 0 -1000
            IsFixedPitch false
            UnderlinePosition 400
            EndDirection
            EndFontMetrics
            """);

        Assert.Equal(2, both.MetricsSets);
        Assert.Equal(new AfmVector(500, 880), both.VVector);
        Assert.True(both.IsFixedV);
        Assert.NotNull(both.Horizontal);
        Assert.NotNull(both.Vertical);
        Assert.Equal(-12, both.Horizontal.ItalicAngle);
        Assert.Equal(-100, both.Horizontal.UnderlinePosition);
        Assert.False(both.Horizontal.IsFixedPitch);
        Assert.Null(both.Vertical.ItalicAngle);
        Assert.Equal(400, both.Vertical.UnderlinePosition);
        Assert.Equal(new AfmVector(0, -1000), both.Vertical.CharWidth);
        Assert.False(both.Vertical.IsFixedPitch);

        // StartDirection 2: both directions have the same metrics. IsFixedV can say that the vectors differ.
        var same = AfmFontMetrics.Parse("""
            StartFontMetrics 4.1
            MetricsSets 2
            VVector 500 880
            IsFixedV false
            StartDirection 2
            CharWidth 1000 0
            EndDirection
            EndFontMetrics
            """);
        Assert.False(same.IsFixedV);
        Assert.Equal(new AfmVector(1000, 0), same.Horizontal?.CharWidth);
        Assert.Equal(new AfmVector(1000, 0), same.Vertical?.CharWidth);
        Assert.True(same.Horizontal?.IsFixedPitch);
        Assert.True(same.Vertical?.IsFixedPitch);

        // The vertical font of section 11.3: direction 1 only.
        var vertical = AfmFontMetrics.Parse("""
            StartFontMetrics 3.0
            MetricsSets 1
            FontName Ryumin-Light-V
            StartDirection 1
            ItalicAngle 0
            CharWidth 0 -1000
            EndDirection
            StartCharMetrics 2
            CH <2121> ; B 0 0 0 0 ;
            CH <2122> ; B 211 -337 435 -81 ;
            EndCharMetrics
            EndFontMetrics
            """);
        Assert.Equal(1, vertical.MetricsSets);
        Assert.Null(vertical.Horizontal);
        Assert.Equal(new AfmVector(0, -1000), vertical.Vertical?.CharWidth);
        Assert.Equal(new AfmVector(0, -1000), vertical.GetVerticalWidth(vertical.GetCharacterByCode(0x2122)!));
        Assert.Null(vertical.GetWidth(vertical.GetCharacterByCode(0x2121)!));
    }

    [Fact]
    public void AnAfmFileGivesItsKerningAndItsCompositeCharacters()
    {
        var metrics = AfmFontMetrics.Parse("""
            StartFontMetrics 4.1
            StartCharMetrics 4
            C 65 ; WX 722 ; N A ;
            C 86 ; WX 722 ; N V ;
            C 121 ; WX 500 ; N y ;
            C 196 ; WX 333 ; N acute ;
            EndCharMetrics
            StartKernData
            StartTrackKern 3
            Comment Light kerning
            TrackKern -1 14 0 72 -1.89
            TrackKern -3 6 -.1 72 -3.78
            TrackKern -1 1 1 2 2
            EndTrackKern
            StartKernPairs 6
            KPX A V -129
            KPY A y 12
            KP V A -100 5
            KPH <41> <79> -92 0
            KPX A V -1
            KPX A missing -40
            EndKernPairs
            StartKernPairs1 1
            KPY A V -50
            EndKernPairs
            EndKernData
            StartComposites 2
            CC Aacute 2; PCC A 0 0; PCC acute 194 214;
            CC Vacute 2 ; PCC V 0 0 ; PCC acute 194.5 -3 ;
            EndComposites
            EndFontMetrics
            """);

        // A pair given by names gets the codes of its characters, a pair given by codes (KPH) gets their names.
        Assert.Equal(
            [
                new AfmKerningPair("A", "V", 65, 86, -129, 0),
                new AfmKerningPair("A", "y", 65, 121, 0, 12),
                new AfmKerningPair("V", "A", 86, 65, -100, 5),
                new AfmKerningPair("A", "y", 65, 121, -92, 0),
                new AfmKerningPair("A", "V", 65, 86, -1, 0),
                new AfmKerningPair("A", "missing", 65, null, -40, 0),
            ],
            metrics.KerningPairs);

        // When the file has a pair twice, the first one applies.
        Assert.Equal(new AfmVector(-129, 0), metrics.GetKerning("A", "V"));
        Assert.Equal(new AfmVector(-129, 0), metrics.GetKerning(65, 86));
        Assert.Equal(new AfmVector(0, 12), metrics.GetKerning("A", "y"));
        Assert.Equal(new AfmVector(-100, 5), metrics.GetKerning(86, 65));
        Assert.Equal(new AfmVector(-40, 0), metrics.GetKerning("A", "missing"));
        Assert.Equal(default, metrics.GetKerning("V", "y"));
        Assert.Equal(default, metrics.GetKerning(1, 2));

        Assert.Equal([new AfmKerningPair("A", "V", 65, 86, 0, -50)], metrics.VerticalKerningPairs);
        Assert.Equal(new AfmVector(0, -50), metrics.GetVerticalKerning("A", "V"));
        Assert.Equal(new AfmVector(0, -50), metrics.GetVerticalKerning(65, 86));
        Assert.Equal(default, metrics.GetVerticalKerning("V", "A"));

        // Section 9.1: constant below the minimum and above the maximum point size, linear in between.
        Assert.Equal([new AfmTrackKerning(-1, 14, 0, 72, -1.89), new AfmTrackKerning(-3, 6, -0.1, 72, -3.78), new AfmTrackKerning(-1, 1, 1, 2, 2)], metrics.TrackKerning);
        Assert.Equal(["Light kerning"], metrics.Comments);
        Assert.Equal(0, metrics.GetTrackKerning(-1, 6));
        Assert.Equal(0, metrics.GetTrackKerning(-1, 14));
        Assert.Equal(-0.945, metrics.GetTrackKerning(-1, 43), 1e-12);
        Assert.Equal(-1.89, metrics.GetTrackKerning(-1, 72));
        Assert.Equal(-1.89, metrics.GetTrackKerning(-1, 100));
        Assert.Equal(-0.1, metrics.GetTrackKerning(-3, 6));
        Assert.Equal(-1.94, metrics.GetTrackKerning(-3, 39), 1e-12);
        Assert.Equal(0, metrics.GetTrackKerning(-2, 12));
        Assert.Equal(1, new AfmTrackKerning(0, 10, 1, 10, 2).GetKerning(10));
        Assert.Equal(2, new AfmTrackKerning(0, 10, 1, 10, 2).GetKerning(11));

        // Point sizes so close that the slope of the line is not a number.
        Assert.Equal(0, new AfmTrackKerning(0, 0, -5, 1e-320, 5).GetKerning(5e-321), 1e-9);

        Assert.HasCount(2, metrics.Composites);
        Assert.Equal("Aacute", metrics.Composites[0].Name);
        Assert.Equal([new AfmCompositePart("A", 0, 0), new AfmCompositePart("acute", 194, 214)], metrics.Composites[0].Parts);
        Assert.Equal("Vacute", metrics.Composites[1].Name);
        Assert.Equal([new AfmCompositePart("V", 0, 0), new AfmCompositePart("acute", 194.5, -3)], metrics.Composites[1].Parts);
    }

    [Fact]
    public void AfmCharacterCodesThatAreMultiplesOfOneNumberAreIndexed()
    {
        // Codes that an integer hash puts in one bucket of a dictionary (multiples of one of its prime sizes), and pairs
        // given by codes: every code still finds its character, and every pair its names.
        const int Count = 2000;
        const int Step = 43853;
        var text = new StringBuilder("StartFontMetrics 4.1\nStartCharMetrics\n");
        for (var i = 0; i < Count; i++)
        {
            text.Append(System.Globalization.CultureInfo.InvariantCulture, $"C {i * Step} ; WX {i} ; N c{i} ;\n");
        }

        text.Append("EndCharMetrics\nStartKernPairs\n");
        for (var i = 1; i < Count; i++)
        {
            text.Append(System.Globalization.CultureInfo.InvariantCulture, $"KPH <{(i - 1) * Step:X}> <{i * Step:X}> {-i} 0\n");
        }

        text.Append("EndKernPairs\nEndFontMetrics\n");
        var metrics = AfmFontMetrics.Parse(text.ToString());

        Assert.Equal("c1999", metrics.GetCharacterByCode(1999 * Step)?.Name);
        Assert.Null(metrics.GetCharacterByCode(Step + 1));
        Assert.HasCount(Count - 1, metrics.KerningPairs);
        for (var i = 1; i < Count; i++)
        {
            Assert.Equal(new AfmKerningPair($"c{i - 1}", $"c{i}", (i - 1) * Step, i * Step, -i, 0), metrics.KerningPairs[i - 1]);
        }

        Assert.Equal(new AfmVector(-1500, 0), metrics.GetKerning("c1499", "c1500"));
    }

    [Theory]
    [InlineData("StartCharMetrics 1", "C {0}", "EndCharMetrics", 240)]
    [InlineData("StartCharMetrics 1", "C {0} ; WX 500 ; N a ; B 1 2 3 4 ;", "EndCharMetrics", 300)]
    [InlineData("StartKernPairs 1", "KPX a b{0} -10", "EndKernPairs", 420)]
    [InlineData("StartComposites 1", "CC a 1 ; PCC b 1 1 ;", "EndComposites", 165)]
    public void TheMemoryOfAnAfmFileIsInProportionToItsLines(string start, string line, string end, int bytesPerLine)
    {
        const int Count = 20_000;
        var text = new StringBuilder("StartFontMetrics 4.1\n").Append(start).Append('\n');
        for (var i = 0; i < Count; i++)
        {
            text.Append(line.Replace("{0}", i.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)).Append('\n');
        }

        var file = text.Append(end).Append("\nEndFontMetrics\n").ToString();
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var metrics = AfmFontMetrics.Parse(file);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - allocated, 0, (long)Count * bytesPerLine);
        Assert.Equal(Count, metrics.CharacterMetrics.Count + metrics.KerningPairs.Count + metrics.Composites.Count);
    }

    [Fact]
    public void AnAfmFileHasAsManyCharactersAsAFontCanHave()
    {
        // Far more characters than the 65,536 glyphs of a font are read, but not a number without bound.
        const int Limit = 1024 * 1024;
        var text = "StartFontMetrics 4.1\nStartCharMetrics 1\n" + string.Concat(Enumerable.Repeat("C 1\n", Limit)) + "EndCharMetrics\nEndFontMetrics\n";
        Assert.HasCount(Limit, AfmFontMetrics.Parse(text).CharacterMetrics);
        var exception = Assert.Throws<InvalidFontException>(() => AfmFontMetrics.Parse(text.Replace("EndCharMetrics", "C 2\nEndCharMetrics", StringComparison.Ordinal)));
        Assert.Contains("more than 1048576 characters", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void KerningPairsOutsideKernDataAreRead()
    {
        // Section 9 puts the pairs and the tracks in StartKernData; some files have them directly in the file.
        var metrics = AfmFontMetrics.Parse("""
            StartFontMetrics 4.1
            StartKernPairs 1
            KPX A V -70
            EndKernPairs
            StartTrackKern 1
            TrackKern 0 6 0 72 -1
            EndTrackKern
            EndFontMetrics
            """);

        Assert.Equal([new AfmKerningPair("A", "V", null, null, -70, 0)], metrics.KerningPairs);
        Assert.Equal(new AfmVector(-70, 0), metrics.GetKerning("A", "V"));
        Assert.Equal(-1, metrics.GetTrackKerning(0, 72));
    }

    [Theory]
    [InlineData("", 1, "the file is empty.")]
    [InlineData("FontName Sample\nEndFontMetrics", 1, "the file does not start with StartFontMetrics.")]
    [InlineData("\nStartFontMetrics 4.1\nEndFontMetrics", 1, "the file does not start with StartFontMetrics.")]
    [InlineData("StartFontMetrics\nEndFontMetrics", 1, "StartFontMetrics has no version.")]
    [InlineData("StartFontMetrics 4.1\nFontName Sample", 2, "EndFontMetrics is missing.")]
    [InlineData("StartFontMetrics 4.1\nStartCharMetrics 1\nC 32 ; WX 250 ;\nEndFontMetrics", 4, "EndFontMetrics is not expected in the StartCharMetrics section.")]
    [InlineData("StartFontMetrics 4.1\nStartCharMetrics 1\nC 32 ; WX 250 ;", 3, "the StartCharMetrics section is not closed.")]
    [InlineData("StartFontMetrics 4.1\nEndCharMetrics\nEndFontMetrics", 2, "EndCharMetrics is not expected in the StartFontMetrics section.")]
    [InlineData("StartFontMetrics 4.1\nEndKernPairs\nEndFontMetrics", 2, "EndKernPairs is not expected in the StartFontMetrics section.")]
    [InlineData("StartFontMetrics 4.1\nStartKernData\nStartCharMetrics 1\nEndCharMetrics\nEndKernData\nEndFontMetrics", 3, "StartCharMetrics is not expected in the StartKernData section.")]
    [InlineData("StartFontMetrics 4.1\nStartDirection 0\nStartDirection 1\nEndDirection\nEndFontMetrics", 3, "StartDirection is not expected in the StartDirection section.")]
    [InlineData("StartFontMetrics 4.1\nCapHeight abc\nEndFontMetrics", 2, "the value 'abc' of CapHeight is not a number in range.")]
    [InlineData("StartFontMetrics 4.1\nCapHeight NaN\nEndFontMetrics", 2, "the value 'NaN' of CapHeight is not a number in range.")]
    [InlineData("StartFontMetrics 4.1\nCapHeight Infinity\nEndFontMetrics", 2, "the value 'Infinity' of CapHeight is not a number in range.")]
    [InlineData("StartFontMetrics 4.1\nCapHeight 1e30\nEndFontMetrics", 2, "the value '1e30' of CapHeight is not a number in range.")]
    [InlineData("StartFontMetrics 4.1\nCapHeight 0x10\nEndFontMetrics", 2, "the value '0x10' of CapHeight is not a number in range.")]
    [InlineData("StartFontMetrics 4.1\nFontBBox 1 2 3\nEndFontMetrics", 2, "FontBBox has fewer values than it needs.")]
    [InlineData("StartFontMetrics 4.1\nCharacters 1.5\nEndFontMetrics", 2, "the value '1.5' of Characters is not an integer.")]
    [InlineData("StartFontMetrics 4.1\nIsFixedPitch yes\nEndFontMetrics", 2, "the value 'yes' of IsFixedPitch is not true or false.")]
    [InlineData("StartFontMetrics 4.1\nMetricsSets 3\nEndFontMetrics", 2, "MetricsSets is 3, which is not 0, 1 or 2.")]
    [InlineData("StartFontMetrics 4.1\nStartDirection 3\nEndDirection\nEndFontMetrics", 2, "StartDirection has the direction 3, which is not 0, 1 or 2.")]
    [InlineData("StartFontMetrics 4.1\nStartCharMetrics 1\nWX 250 ; N space ;\nEndCharMetrics\nEndFontMetrics", 3, "the metrics of a character have no code (C or CH).")]
    [InlineData("StartFontMetrics 4.1\nStartCharMetrics 1\nCH 41 ;\nEndCharMetrics\nEndFontMetrics", 3, "the value '41' of CH is not a hexadecimal code between angle brackets.")]
    [InlineData("StartFontMetrics 4.1\nStartCharMetrics 1\nCH <FFFFFFFF> ;\nEndCharMetrics\nEndFontMetrics", 3, "the value '<FFFFFFFF>' of CH is not a hexadecimal code between angle brackets.")]
    [InlineData("StartFontMetrics 4.1\nStartCharMetrics 1\nCH <> ;\nEndCharMetrics\nEndFontMetrics", 3, "the value '<>' of CH is not a hexadecimal code between angle brackets.")]
    [InlineData("StartFontMetrics 4.1\nStartCharMetrics 1\nC 65 ; L fi ;\nEndCharMetrics\nEndFontMetrics", 3, "L has fewer values than it needs.")]
    [InlineData("StartFontMetrics 4.1\nStartKernPairs 1\nKPX A V\nEndKernPairs\nEndFontMetrics", 3, "KPX has fewer values than it needs.")]
    [InlineData("StartFontMetrics 4.1\nStartTrackKern 1\nTrackKern -1 14 0 72\nEndTrackKern\nEndFontMetrics", 3, "TrackKern has fewer values than it needs.")]
    [InlineData("StartFontMetrics 4.1\nStartComposites 1\nPCC A 0 0 ; CC Aacute 1 ;\nEndComposites\nEndFontMetrics", 3, "PCC comes before the CC key of its composite character.")]
    [InlineData("StartFontMetrics 4.1\nStartCharMetrics 1\nC 65 ; N 01234567890123456789012345678901234567890123456789 ; WX wide0123456789012345678901234567890123456789 ;\nEndCharMetrics\nEndFontMetrics", 3, "the value 'wide0123456789012345678901234567...' of WX is not a number in range.")]
    public void InvalidAfmFilesAreRejectedWithTheLineOfTheError(string text, int line, string message)
    {
        var exception = Assert.Throws<InvalidFontException>(() => AfmFontMetrics.Parse(text));

        Assert.Equal($"The AFM file is invalid: line {line}: {message}", exception.Message);
    }

    [Theory]
    [InlineData("StartMasterFontMetrics 4.0\nFontName MyriadMM\nEndMasterFontMetrics", "AMFM")]
    [InlineData("StartCompFontMetrics 3.0\nFontName Ryumin-Light-V\nEndCompFontMetrics", "ACFM")]
    public void MultipleMasterAndCompositeMetricsFilesAreNotSupported(string text, string feature)
    {
        var exception = Assert.Throws<UnsupportedFontFeatureException>(() => AfmFontMetrics.Parse(text));

        Assert.Equal(feature, exception.Feature);
    }

    [Fact]
    public void TheFontLoaderSaysThatAnAfmFileHasNoGlyphs()
    {
        var environment = new PooledFontEnvironment(FontResourceLimits.Default, 1024 * 1024);

        var exception = Assert.Throws<UnknownFontFormatException>(() => FontLoader.Load("StartFontMetrics 4.1\nEndFontMetrics\n"u8, environment));

        Assert.Equal("The data is not a font: it is an AFM file (Adobe Font Metrics), which has metrics but no glyphs. Read it with AfmFontMetrics.", exception.Message);
        Assert.Contains("AfmFontMetrics", Assert.Throws<UnknownFontFormatException>(() => FontLoader.Load("StartMasterFontMetrics 4.0\n"u8, environment)).Message);
    }

    [Fact]
    public void CffFontReadsTheCffTableOfAFont()
    {
        var face = Font.Load(FixtureRoot.GetDirectory() / "fonts/noto-sans-cff/NotoSans-Regular.subset.otf").Face;
        Assert.True(face.TryGetTable(FontTags.Cff, out var table));

        var cff = CffFont.Load(table.Span);

        Assert.Equal(face.GlyphCount, cff.GlyphCount);
        Assert.False(cff.IsCidKeyed);
        Assert.Equal([0.001, 0, 0, 0.001, 0, 0], cff.FontMatrix);
        var a = face.MapCodePoint('A');
        Assert.Equal("A", cff.GetGlyphName(a));
        Assert.Equal(a, cff.GetGlyphByName("A"));
        Assert.Equal(0, cff.GetGlyphByName("no-such-glyph"));
        Assert.Equal(a, cff.GetGlyphByCid(a));
        Assert.Null(cff.GetGlyphName(cff.GlyphCount));
        Assert.Equal("", GetOutline(cff, cff.GlyphCount));

        // The outlines are the ones of the font
        for (var glyph = 0; glyph < face.GlyphCount; glyph++)
        {
            Assert.Equal(GetFaceOutline(face, glyph), GetOutline(cff, glyph));
        }

        Assert.Throws<InvalidFontException>(() => CffFont.Load([1, 0]));

        static string GetOutline(CffFont font, int glyph)
        {
            var sink = new FontTestSupport.SvgPathSink();
            var budget = new GlyphBudget(FontResourceLimits.Default);
            font.DecodeOutline(glyph, sink, ref budget);
            return sink.ToString();
        }
    }

    [Fact]
    public void CffFontDecodesEachCustomStringOnceWhenTheCharsetGivesItToManyGlyphs()
    {
        // All the glyphs after .notdef have the first custom string (391), a long one: they share one decoded name
        var cff = new FontCffWriter();
        for (var i = 0; i < 1000; i++)
        {
            cff.CharStrings.Add(new FontCharstring().Op(FontCharstring.EndChar).ToArray());
        }

        cff.Strings.Add(Enumerable.Repeat((byte)'a', 100_000).ToArray());
        cff.Charset = Enumerable.Repeat(391, cff.CharStrings.Count - 1).ToArray();

        var font = CffFont.Load(cff.Write("Font"));

        var name = font.GetGlyphName(1);
        Assert.NotNull(name);
        Assert.Equal(new string('a', 100_000), name);
        for (var glyph = 2; glyph < font.GlyphCount; glyph++)
        {
            Assert.Same(name, font.GetGlyphName(glyph));
        }

        Assert.Equal(1, font.GetGlyphByName(name));
    }

    [Fact]
    public void CffFontRejectsStringsThatOverlap()
    {
        // The objects of an INDEX follow each other. Offsets that go back give the same 10,000 bytes to every other string:
        // the names would take 5 MB, from a font of 13 KB
        var cff = new FontCffWriter();
        for (var i = 0; i <= 1000; i++)
        {
            cff.CharStrings.Add(new FontCharstring().Op(FontCharstring.EndChar).ToArray());
            cff.Strings.Add(i == 0 ? Enumerable.Repeat((byte)'a', 10_000).ToArray() : []);
        }

        cff.Charset = Enumerable.Range(0, 1000).Select(i => 391 + (i / 2 * 2)).ToArray();
        var table = cff.Write("Font");
        Assert.HasCount(10_000, CffFont.Load(table).GetGlyphName(1)!);

        MakeEveryOtherObjectTheFirstOne(table, cff.WriteIndex(cff.Strings));
        var exception = Assert.Throws<InvalidFontException>(() => CffFont.Load(table));
        Assert.Contains("strings that overlap", exception.Message);
    }

    /// <summary>Edits the offsets of an INDEX of a table so that the objects of even index are all the first one; the others are invalid.</summary>
    private static void MakeEveryOtherObjectTheFirstOne(byte[] table, byte[] index)
    {
        var start = table.AsSpan().IndexOf(index);
        Assert.True(start >= 0);
        var count = BinaryPrimitives.ReadUInt16BigEndian(index);
        var offsetSize = index[2];
        var offsets = table.AsSpan(start + 3);
        var end = offsets.Slice(offsetSize, offsetSize).ToArray();
        for (var i = 2; i + 1 < count; i += 2)
        {
            offsets[..offsetSize].CopyTo(offsets[(i * offsetSize)..]);
            end.CopyTo(offsets[((i + 1) * offsetSize)..]);
        }
    }

    [Fact]
    public void CffFontReadsThePredefinedCharsetsAndEncodings()
    {
        // The hashes are the ones of the names in the text of the appendices B and C of the specification. FreeType gives
        // the same names, except the one of the code 175 of the expert encoding (Dotaccentsmall instead of Macronsmall).
        var expert = Load(charset: 1, encoding: 1);
        Assert.Equal([".notdef", "space", "exclamsmall", "Hungarumlautsmall"], Enumerable.Range(0, 4).Select(expert.GetGlyphName));
        Assert.Equal(("Ydieresissmall", null, 0), (expert.GetGlyphName(165), expert.GetGlyphName(166), expert.GetGlyphByName("A")));
        Assert.Equal("186B19ADB2CDE43C2BD79FAE30FC62202037B7590E418EA913C7A7A6ABBD3132", GetHash(Enumerable.Range(0, 166).Select(expert.GetGlyphName)));
        Assert.Equal((1, "Asmall", "Macronsmall", 0), (expert.GetGlyphByCode(' '), GetNameOfCode(expert, 'a'), GetNameOfCode(expert, 175), expert.GetGlyphByCode('F')));
        Assert.Equal("7351DC0DDFF1809531F1D1610BAAEA445FBE673D636B5C51B1CB0C284A8354C7", GetHash(Enumerable.Range(0, 256).Where(code => expert.GetGlyphByCode(code) != 0).Select(code => string.Create(CultureInfo.InvariantCulture, $"{code}={GetNameOfCode(expert, code)}"))));

        var subset = Load(charset: 2, encoding: 1);
        Assert.Equal(("dollaroldstyle", "periodinferior", null), (subset.GetGlyphName(2), subset.GetGlyphName(85), subset.GetGlyphName(87)));
        Assert.Equal("3BF9C8D23BACE61D11C66B3C29B467BD576B34C6B58596C8A97926D809587620", GetHash(Enumerable.Range(0, 87).Select(subset.GetGlyphName)));
        Assert.Equal((0, "zerooldstyle"), (subset.GetGlyphByCode('a'), GetNameOfCode(subset, '0')));

        // The ISOAdobe charset has the first 229 standard strings, in order
        var iso = Load(charset: 0, encoding: 0);
        Assert.Equal(("space", "zcaron", "exclamsmall"), (iso.GetGlyphName(1), iso.GetGlyphName(228), iso.GetGlyphName(229)));
        Assert.Equal((34, "A"), (iso.GetGlyphByCode('A'), GetNameOfCode(iso, 'A')));

        static CffFont Load(int charset, int encoding)
        {
            var cff = new FontCffWriter { PredefinedCharset = charset, PredefinedEncoding = encoding };
            for (var i = 0; i < 230; i++)
            {
                cff.CharStrings.Add(new FontCharstring().Op(FontCharstring.EndChar).ToArray());
            }

            return CffFont.Load(cff.Write("Font"));
        }

        static string? GetNameOfCode(CffFont font, int code) => font.GetGlyphName(font.GetGlyphByCode(code));
        static string GetHash(IEnumerable<string?> names) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.ASCII.GetBytes(string.Join(' ', names))));
    }

    [Fact]
    public void TheStandardEncodingIsTheOneOfTheStandardFonts()
    {
        var metrics = AfmFontMetrics.GetStandardFont("Times-Roman");
        Assert.NotNull(metrics);
        var expected = Enumerable.Range(0, 256).Select(code => metrics.GetCharacterByCode(code)?.Name).ToArray();
        Assert.Equal(149, expected.Count(name => name is not null));
        Assert.Equal(expected, CffPredefinedTables.StandardEncoding.Value);
    }

    [Fact]
    public void CffFontAppliesTheMatrixOfTheFontDictOfEachGlyph()
    {
        // The outlines are in the units of the matrix of the first font DICT: the ones of the second font DICT, which has
        // twice the units and a translation, and of the third one, which is slanted, are transformed to these units
        var cff = CreateCffWithMatrices(["0.001", "0", "0", "0.001", "0", "0"], ["1", "0", "0", "1", "0", "0"], ["0.5", "0", "0", "0.5", "10", "20"], ["1", "0", "0.5", "1", "0", "0"]);
        var font = CffFont.Load(cff.Write("Font"));
        Assert.Equal([0.001, 0, 0, 0.001, 0, 0], font.FontMatrix.Select(value => Math.Round(value, 12, MidpointRounding.AwayFromZero)));
        Assert.Equal("M100,0L300,0L300,400L100,0Z", GetCffFontOutline(font, 1));
        Assert.Equal("M60,20L160,20L160,220L60,20Z", GetCffFontOutline(font, 2));
        Assert.Equal("M100,0L300,0L500,400L100,0Z", GetCffFontOutline(font, 3));

        // Without matrix in the Top DICT and in the second font DICT, the glyphs of this font DICT have the default matrix
        cff = CreateCffWithMatrices(topMatrix: null, ["0.002", "0", "0", "0.002", "0", "0"], null);
        font = CffFont.Load(cff.Write("Font"));
        Assert.Equal([0.002, 0, 0, 0.002, 0, 0], font.FontMatrix);
        Assert.Equal("M100,0L300,0L300,400L100,0Z", GetCffFontOutline(font, 1));
        Assert.Equal("M50,0L150,0L150,200L50,0Z", GetCffFontOutline(font, 2));
    }

    /// <summary>Writes a CID-keyed font with a matrix per font DICT: the glyph 0 is empty, and each font DICT has a glyph with the same outline.</summary>
    private static FontCffWriter CreateCffWithMatrices(string[]? topMatrix, params string[]?[] fontDictMatrices)
    {
        var cff = new FontCffWriter { FontMatrix = topMatrix, FontDictOfGlyphs = [0, .. Enumerable.Range(0, fontDictMatrices.Length)] };
        cff.LocalSubroutines.Clear();
        cff.CharStrings.Add(new FontCharstring().Op(FontCharstring.EndChar).ToArray());
        foreach (var matrix in fontDictMatrices)
        {
            cff.LocalSubroutines.Add([]);
            cff.FontDictMatrices.Add(matrix);
            cff.CharStrings.Add(new FontCharstring().Op(FontCharstring.RMoveTo, 100, 0).Op(FontCharstring.RLineTo, 200, 0, 0, 400).Op(FontCharstring.EndChar).ToArray());
        }

        return cff;
    }

    private static string GetCffFontOutline(CffFont font, int glyph)
    {
        var sink = new FontTestSupport.SvgPathSink();
        var budget = new GlyphBudget(FontResourceLimits.Default);
        font.DecodeOutline(glyph, sink, ref budget);
        return sink.ToString();
    }

    [Fact]
    public void CffFontNeverGivesAPointThatIsNotFinite()
    {
        // The accent of the glyph 2 is moved by 30000^128, which is infinite: the charstring multiplies the number by
        // itself seven times. The charset gives the glyph 34 the name A.
        var cff = new FontCffWriter();
        for (var i = 0; i < 35; i++)
        {
            cff.CharStrings.Add(new FontCharstring().Op(FontCharstring.RMoveTo, 100, 0).Op(FontCharstring.RLineTo, 200, 0, 0, 400).Op(FontCharstring.EndChar).ToArray());
        }

        cff.CharStrings[2] = CreateAccentedGlyph(squareCount: 7);
        cff.CharStrings[3] = CreateAccentedGlyph(squareCount: 0);
        var font = CffFont.Load(cff.Write("Font"));
        Assert.Throws<InvalidFontException>(() => GetCffFontOutline(font, 2));

        // Each component is closed once
        Assert.Equal("M100,0L300,0L300,400L100,0ZM30100,0L30300,0L30300,400L30100,0Z", GetCffFontOutline(font, 3));

        // A matrix whose values, or whose product with another one, are not finite or are not the ones of a font
        foreach (var value in (string[])["1E300", "-1E300", "1E30"])
        {
            Assert.Throws<InvalidFontException>(() => CffFont.Load(CreateCffWithMatrices([value, "0", "0", "0.001", "0", "0"], (string[]?)null).Write("Font")));
            Assert.Throws<InvalidFontException>(() => CffFont.Load(CreateCffWithMatrices(["1E10", "0", "0", "0.001", "0", "0"], [value, "0", "0", "1", "0", "0"]).Write("Font")));
            font = CffFont.Load(CreateCffWithMatrices(topMatrix: null, null, [value, "0", "0", "0.001", "0", "0"]).Write("Font"));
            Assert.Equal("M100,0L300,0L300,400L100,0Z", GetCffFontOutline(font, 1));
            Assert.Throws<InvalidFontException>(() => GetCffFontOutline(font, 2));
        }

        static byte[] CreateAccentedGlyph(int squareCount)
        {
            var result = new FontCharstring().Numbers(30000);
            for (var i = 0; i < squareCount; i++)
            {
                result.Escape(FontCharstring.Dup).Escape(FontCharstring.Mul);
            }

            return result.Op(FontCharstring.EndChar, 0, 65, 65).ToArray();
        }
    }

    [Fact]
    public void ACharstringDoesNotReadTheArgumentsOfAnotherOne()
    {
        // The storage of the arguments is not cleared for each glyph: the result of a charstring is the same whatever the
        // storage holds, for every operator with any number of arguments, and for a second operator after it
        var outcomes = new HashSet<string>(StringComparer.Ordinal);
        for (var @operator = 0; @operator < 32 + 40; @operator++)
        {
            for (var count = 0; count <= 14; count++)
            {
                var charstring = new FontCharstring().Op(FontCharstring.RMoveTo, 1, 2).Numbers(Enumerable.Range(1, count).ToArray());
                charstring = @operator < 32 ? charstring.Op(@operator) : charstring.Escape(@operator - 32);
                var code = charstring.Op(FontCharstring.RLineTo).Escape(FontCharstring.HFlex).ToArray();
                foreach (var isCff2 in (bool[])[false, true])
                {
                    var expected = Run(code, 0, isCff2);
                    Assert.Equal(expected, Run(code, 7, isCff2));
                    Assert.Equal(expected, Run(code, double.NaN, isCff2));
                    outcomes.Add(expected);
                }
            }
        }

        Assert.HasCountGreaterThan(50, outcomes);

        static string Run(byte[] code, double content, bool isCff2)
        {
            var storage = new double[CffCharstringInterpreter.StorageSize];
            var blend = new double[CffCharstringInterpreter.StackSize];
            Array.Fill(storage, content);
            Array.Fill(blend, content);
            var sink = new FontTestSupport.SvgPathSink();
            var budget = new GlyphBudget(FontResourceLimits.Default);
            var interpreter = isCff2
                ? new CffCharstringInterpreter(code, default, default, sink, ref budget, storage, variationStore: 0, variationStoreIndex: 0, scalars: [], blend)
                : new CffCharstringInterpreter(code, default, default, sink, ref budget, storage);
            try
            {
                interpreter.Run(code);
                return sink.ToString();
            }
            catch (FontException exception)
            {
                return sink.ToString() + exception.Message;
            }
        }
    }

    [Fact]
    public void TheHintsOfACffGlyphAreThoseOfItsCharstring()
    {
        // fontTools reads the same stems and masks (subroutines included): a stem is its first edge and its width, a
        // mask its bytes. Glyph 2 has the ghost hint 8 -21 (a bottom edge at -13), glyph 3 the ghost hint 21 -21.
        var face = Font.Load(FixtureRoot.GetDirectory() / "fonts/noto-sans-cjk-kr/NotoSansCJKkr-Regular.letters.otf").Face;
        Assert.Equal("", GetHints(face, 1));
        Assert.Equal("H-13/139 H8/-21 V73/132 M60 Ma0 M60", GetHints(face, 2));
        Assert.Equal("H21/-21 H224/73 H658/75 V4/600", GetHints(face, 3));
        Assert.Equal("H398/64 H547/62 H689/64 V152/80 V686/81", GetHints(face, 10));
        Assert.Equal("H-78/55.5 H-78/62 H71/63 V488/73 V693/73 Mb8 M78", GetHints(face, 200));
        Assert.Equal("H380/60 H548/59 H703/62 H706/59 V71/67 V216/68 V313/201 V439/75 Mde Mee Med Mdd", GetHints(face, 300));

        // The hints do not change the outline.
        for (var glyph = 0; glyph < face.GlyphCount; glyph += 37)
        {
            var recorder = new HintRecorder();
            var budget = new GlyphBudget(FontResourceLimits.Default);
            using var scratch = new GlyphScratch(face.Data.Environment.CreateAllocator("test"));
            face.DecodeOutline(glyph, recorder, scratch, ref budget);
            Assert.Equal(GetFaceOutline(face, glyph), recorder.Outline.ToString());
        }

        // The private DICT of the font DICT of each glyph.
        var hintBudget = new GlyphBudget(FontResourceLimits.Default);
        var latin = face.GetCffHintValues(2, ref hintBudget)!;
        Assert.Equal([-13.0, 0, 543, 557, 733, 747], latin.BlueValues);
        Assert.Equal([-250.0, -229], latin.OtherBlues);
        Assert.Empty(latin.FamilyBlues);
        Assert.Equal((0.039625, 7.0, 1.0, 69.0, 85.0), (latin.BlueScale, latin.BlueShift, latin.BlueFuzz, latin.StdHW, latin.StdVW));
        Assert.Equal([69.0, 79, 88], latin.StemSnapH);
        Assert.Equal([85.0, 95, 111], latin.StemSnapV);
        var ideographs = face.GetCffHintValues(200, ref hintBudget)!;
        Assert.Equal([-250.0, -250, 1100, 1100], ideographs.BlueValues);
        Assert.Empty(ideographs.OtherBlues);
        Assert.Equal((65.0, 75.0), (ideographs.StdHW, ideographs.StdVW));
        Assert.Equal([39.0, 50, 65], ideographs.StemSnapH);
    }

    [Fact]
    public void TheHintingValuesOfACff2FontAreBlended()
    {
        // The blue values of the font are blended for the 5 regions of its store; fontTools gives the values of the
        // default instance and, for each one, a delta per region. At wght=0 (-1), only the second region applies, with
        // the scalar 1.
        var face = Font.Load(FixtureRoot.GetDirectory() / "fonts/text-rendering-tests/AdobeVFPrototype-Subset.otf").Face;
        var budget = new GlyphBudget(FontResourceLimits.Default);
        var values = face.GetCffHintValues(1, ref budget)!;
        Assert.Equal([-20.0, 0, 487, 503, 515, 531, 536, 552, 624, 640, 652, 672, 711, 731], values.BlueValues);
        Assert.Equal([-232.0, -222], values.OtherBlues);
        Assert.Equal((0.0375, 7.0, 0.0, 74.0, 190.0), (values.BlueScale, values.BlueShift, values.BlueFuzz, values.StdHW, values.StdVW));
        Assert.Equal([60.0, 74], values.StemSnapH);

        var light = face.WithCoordinates([0, 0]).GetCffHintValues(1, ref budget)!;
        Assert.Equal([-13.0, 0, 470, 483, 534, 547, 556, 569, 654, 667, 677, 690, 738, 758], light.BlueValues);
        Assert.Equal([-255.0, -245], light.OtherBlues);
        Assert.Equal((26.0, 28.0), (light.StdHW, light.StdVW));
        Assert.Equal([20.0, 26], light.StemSnapH);
    }

    [Fact]
    public void ASubsetKeepsTheHintsOfTheCffGlyphs()
    {
        var face = Font.Load(FixtureRoot.GetDirectory() / "fonts/noto-sans-cjk-kr/NotoSansCJKkr-Regular.letters.otf").Face;
        var table = FontSubsetter.SubsetCff(face, [2, 200, 300], "Subset");
        var cff = CffTable.Read(table);
        foreach (var glyph in (int[])[2, 200, 300])
        {
            var recorder = new HintRecorder();
            var budget = new GlyphBudget(FontResourceLimits.Default);
            cff.Decode(table, glyph, recorder, ref budget);
            Assert.Equal(GetHints(face, glyph), recorder.Hints);
            var original = face.GetCffHintValues(glyph, ref budget)!;
            var subset = cff.GetHintValues(table, glyph, ref budget);
            Assert.Equal((original.BlueValues, original.OtherBlues, original.StemSnapH, original.StdHW), (subset.BlueValues, subset.OtherBlues, subset.StemSnapH, subset.StdHW));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FontDictsThatShareAPrivateDictReadItOnce(bool isCff2)
    {
        // Every font DICT of the table refers to the same private DICT of 10,000 bytes: it is read once, the table
        // loads. Font DICTs that each refer to a different part of a large private DICT read much more than the
        // table: an error, not a load whose work grows as the number of font DICTs times the length of the DICT.
        var shared = CffTable.Read(WriteCffWithLargePrivateDict(isCff2, privateLength: 10_000, fontDictCount: 2_000, overlaps: false, selectedFontDict: 0), isCff2);
        Assert.Equal(1, shared.GlyphCount);
        Assert.Equal(1, CffTable.Read(WriteCffWithLargePrivateDict(isCff2, privateLength: 10_000, fontDictCount: 1, overlaps: true), isCff2).GlyphCount);
        var exception = Assert.Throws<InvalidFontException>(() => CffTable.Read(WriteCffWithLargePrivateDict(isCff2, privateLength: 10_000, fontDictCount: 2_000, overlaps: true, selectedFontDict: 0), isCff2));
        Assert.Contains("share their private DICTs too many times", exception.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WhatACffTableKeepsDoesNotGrowWithItsFontDicts(bool isCff2)
    {
        // Font DICTs of a few bytes each: 60,000 of them would keep megabytes. The ones a selector of one byte can select
        // are kept, the others are read when a glyph uses them.
        var few = WriteCffWithLargePrivateDict(isCff2, privateLength: 100, fontDictCount: 500, overlaps: false, selectedFontDict: 0);
        var many = WriteCffWithLargePrivateDict(isCff2, privateLength: 100, fontDictCount: 60_000, overlaps: false, selectedFontDict: 0);
        CffTable.Read(few, isCff2);
        var start = GC.GetAllocatedBytesForCurrentThread();
        CffTable.Read(few, isCff2);
        var fewBytes = GC.GetAllocatedBytesForCurrentThread() - start;
        CffTable.Read(many, isCff2);
        var manyBytes = GC.GetAllocatedBytesForCurrentThread() - start - fewBytes;
        Assert.InRange(manyBytes, 0, (fewBytes * 2) + 10_000);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AGlyphCanUseAFontDictAfterTheOnesThatAreKept(bool isCff2)
    {
        // The font DICT 1,999 is read for the glyph: its 11 bytes and the 100 bytes of its private DICT are charged to the
        // glyph, then the private DICT again for the hinting values
        var table = WriteCffWithLargePrivateDict(isCff2, privateLength: 100, fontDictCount: 2_000, overlaps: false, selectedFontDict: 1_999);
        var cff = CffTable.Read(table, isCff2);
        var budget = new GlyphBudget(FontResourceLimits.Default);
        Assert.Equal(CffHintValues.DefaultBlueScale, cff.GetHintValues(table, 0, ref budget).BlueScale);
        Assert.Equal(211, budget.Used);
        cff.Decode(table, 0, new GlyphBoundsSink(), ref budget);
        Assert.InRange(budget.Used, 211 + 111, 211 + 113);

        table = WriteCffWithLargePrivateDict(isCff2, privateLength: 100, fontDictCount: 2_000, overlaps: false, selectedFontDict: 2_000);
        cff = CffTable.Read(table, isCff2);
        var exception = Assert.Throws<InvalidFontException>(() =>
        {
            var glyphBudget = new GlyphBudget(FontResourceLimits.Default);
            cff.Decode(table, 0, new GlyphBoundsSink(), ref glyphBudget);
        });
        Assert.Contains("font DICT that does not exist", exception.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheHintingValuesOfAGlyphAreChargedToItsBudget(bool isCff2)
    {
        // The private DICT is read again for each glyph a hinter hints: each of its bytes costs an operation of the
        // budget of the glyph, so a private DICT as large as the table does not make every glyph read it for free.
        var table = WriteCffWithLargePrivateDict(isCff2, privateLength: 10_000, fontDictCount: 1, overlaps: false);
        var cff = CffTable.Read(table, isCff2);
        var budget = new GlyphBudget(new FontResourceLimits { MaxGlyphComplexity = 10_000 });
        Assert.Equal(CffHintValues.DefaultBlueScale, cff.GetHintValues(table, 0, ref budget).BlueScale);
        Assert.Throws<FontResourceLimitException>(() =>
        {
            var small = new GlyphBudget(new FontResourceLimits { MaxGlyphComplexity = 9_999 });
            cff.GetHintValues(table, 0, ref small);
        });
    }

    /// <summary>
    /// Writes a CID-keyed CFF table, or a CFF2 table, of one empty glyph whose font DICTs all refer to one private DICT
    /// of entries the reader ignores (<c>StdHW</c> without operand): all of it, or, when they overlap, the part of it
    /// that starts at the index of the font DICT. With a selected font DICT, the table has a selector of format 4, whose
    /// indexes have two bytes.
    /// </summary>
    private static byte[] WriteCffWithLargePrivateDict(bool isCff2, int privateLength, int fontDictCount, bool overlaps, int? selectedFontDict = null)
    {
        // The offsets are written in five bytes: the layout does not depend on their values. CFF: the header, the
        // names, the Top DICT (ROS, CharStrings, FDArray, FDSelect), the strings, the global subroutines and a
        // charstring (endchar). CFF2: the header, the Top DICT (CharStrings, FDArray), the global subroutines and an
        // empty charstring.
        var hasSelector = !isCff2 || selectedFontDict is not null;
        var topDictLength = (isCff2 ? 6 : 11) + 7 + (hasSelector ? 7 : 0);
        var privateOffset = isCff2 ? 5 + topDictLength + 4 + 7 : 4 + 6 + (5 + topDictLength) + 2 + 2 + 6;
        var fdArrayOffset = privateOffset + privateLength;
        var fdSelectOffset = fdArrayOffset + (isCff2 ? 4 : 2) + 1 + ((fontDictCount + 1) * 4) + (fontDictCount * 11);
        var data = new List<byte>();
        if (isCff2)
        {
            data.AddRange([2, 0, 5, 0, (byte)topDictLength]);
            AddInteger(data, 5 + topDictLength + 4);
            data.Add(17);
        }
        else
        {
            data.AddRange([1, 0, 4, 4, 0, 1, 1, 1, 2, (byte)'A', 0, 1, 1, 1, (byte)(1 + topDictLength), 139, 139, 139, 12, 30]);
            AddInteger(data, 44);
            data.Add(17);
        }

        AddInteger(data, fdArrayOffset);
        data.AddRange([12, 36]);
        if (hasSelector)
        {
            AddInteger(data, fdSelectOffset);
            data.AddRange([12, 37]);
        }

        if (isCff2)
        {
            data.AddRange([0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1]);
        }
        else
        {
            data.AddRange([0, 0, 0, 0, 0, 1, 1, 1, 2, 14]);
        }

        Assert.HasCount(privateOffset, data);
        data.AddRange(Enumerable.Repeat((byte)10, privateLength));
        if (isCff2)
        {
            data.AddRange([(byte)(fontDictCount >> 24), (byte)(fontDictCount >> 16), (byte)(fontDictCount >> 8), (byte)fontDictCount]);
        }
        else
        {
            data.AddRange([(byte)(fontDictCount >> 8), (byte)fontDictCount]);
        }

        data.Add(4);
        for (var i = 0; i <= fontDictCount; i++)
        {
            var offset = 1 + (i * 11);
            data.AddRange([(byte)(offset >> 24), (byte)(offset >> 16), (byte)(offset >> 8), (byte)offset]);
        }

        for (var i = 0; i < fontDictCount; i++)
        {
            var start = overlaps ? i : 0;
            AddInteger(data, privateLength - start);
            AddInteger(data, privateOffset + start);
            data.Add(18);
        }

        if (selectedFontDict is { } fontDict)
        {
            // FDSelect, format 4: one range of the glyph 0 with the font DICT, and the number of glyphs.
            Assert.HasCount(fdSelectOffset, data);
            data.AddRange([4, 0, 0, 0, 1, 0, 0, 0, 0, (byte)(fontDict >> 8), (byte)fontDict, 0, 0, 0, 1]);
        }
        else if (!isCff2)
        {
            // FDSelect, format 3: one range of the glyph 0 with the font DICT 0, and the number of glyphs.
            Assert.HasCount(fdSelectOffset, data);
            data.AddRange([3, 0, 1, 0, 0, 0, 0, 1]);
        }

        return [.. data];

        static void AddInteger(List<byte> data, int value) => data.AddRange([29, (byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value]);
    }

    [Fact]
    public void ASubsetWritesTheAccentedCffGlyphsWithTheOutlinesOfTheirComponents()
    {
        // The charset gives each glyph the standard string of its index: glyph 34 is A, glyph 124 is grave. Glyph 2 is
        // made of A (code 65) and grave (code 193) by the deprecated form of endchar, with a width of 250.
        var cff = new FontCffWriter();
        for (var i = 0; i < 125; i++)
        {
            cff.CharStrings.Add(i switch
            {
                2 => new FontCharstring().Op(FontCharstring.EndChar, 250, 100, 200, 65, 193).ToArray(),
                34 => new FontCharstring().Op(FontCharstring.RMoveTo, 10, 0).Op(FontCharstring.RLineTo, 500, 0, 0, 600, -500, 0).Op(FontCharstring.EndChar).ToArray(),
                124 => new FontCharstring().Op(FontCharstring.RMoveTo, 20, 700).Op(FontCharstring.RLineTo, 100, 0, 0, 100).Op(FontCharstring.EndChar).ToArray(),
                _ => new FontCharstring().Op(FontCharstring.EndChar).ToArray(),
            });
        }

        var builder = new FontBuilder { CmapFormats = FontCmapFormats.Format4, UnitsPerEm = 1000 };
        for (var i = 0; i < cff.CharStrings.Count; i++)
        {
            builder.AddGlyph(FontGlyph.Empty(500));
        }

        cff.Apply(builder);
        var face = Font.Load(builder.Build()).Face;
        Assert.True(face.TryGetTable(FontTags.Cff, out var original));

        // The subset is CID-keyed: it has no standard encoding, and its glyphs that are not kept are empty
        var table = FontSubsetter.SubsetCff(face, [2], "Subset");
        Assert.True(CffFont.Load(table).IsCidKeyed);
        Assert.Equal(GetCffOutline(CffFont.Load(original.Span), 2), GetCffOutline(CffFont.Load(table), 2));
        Assert.Equal("M10,0L510,0L510,600L10,600L10,0ZM120,900L220,900L220,1000L120,900Z", GetCffOutline(CffFont.Load(table), 2));
        Assert.Equal(string.Empty, GetCffOutline(CffFont.Load(table), 34));

        // The charstring has the outlines without the deprecated form of endchar (which the font code rejects), and
        // starts with the width: 250 (247 142), then rmoveto 10 0 (149 139 21)
        var budget = new GlyphBudget(FontResourceLimits.Default);
        CffTable.Read(table).Decode(table, 2, new GlyphBoundsSink(), ref budget);
        Assert.True(table.AsSpan().IndexOf((byte[])[247, 142, 149, 139, 21]) >= 0);

        static string GetCffOutline(CffFont font, int glyph)
        {
            var sink = new FontTestSupport.SvgPathSink();
            var budget = new GlyphBudget(FontResourceLimits.Default);
            font.DecodeOutline(glyph, sink, ref budget);
            return sink.ToString();
        }
    }

    [Fact]
    public void ASubsetWritesTheAccentedCffGlyphsWhoseAccentIsFarFromTheBase()
    {
        // Glyph 2 is made of A (code 65) and grave (code 193), moved by (20000, 200). The move from the end of A to the
        // start of the accent and the line that closes the accent are longer than a number of a charstring can describe:
        // they are written as several moves and lines.
        var cff = new FontCffWriter();
        for (var i = 0; i < 125; i++)
        {
            cff.CharStrings.Add(i switch
            {
                2 => new FontCharstring().Op(FontCharstring.EndChar, 250, 20000, 200, 65, 193).ToArray(),
                34 => new FontCharstring().Op(FontCharstring.RMoveTo, 10, 0).Op(FontCharstring.RLineTo, 500, 0, 0, 600, -500, 0).Op(FontCharstring.EndChar).ToArray(),
                124 => new FontCharstring().Op(FontCharstring.RMoveTo, 20000, 700).Op(FontCharstring.RLineTo, 100, 0, 0, 100, -20000, 0, -20000, 0).Op(FontCharstring.EndChar).ToArray(),
                _ => new FontCharstring().Op(FontCharstring.EndChar).ToArray(),
            });
        }

        var builder = new FontBuilder { CmapFormats = FontCmapFormats.Format4, UnitsPerEm = 1000 };
        for (var i = 0; i < cff.CharStrings.Count; i++)
        {
            builder.AddGlyph(FontGlyph.Empty(500));
        }

        cff.Apply(builder);
        var face = Font.Load(builder.Build()).Face;
        Assert.True(face.TryGetTable(FontTags.Cff, out var original));

        var table = FontSubsetter.SubsetCff(face, [2], "Subset");
        Assert.Equal(GetCffBounds(CffFont.Load(original.Span), 2), GetCffBounds(CffFont.Load(table), 2));
        Assert.Equal("M10,0L510,0L510,600L10,600L10,0ZM40000,900L40100,900L40100,1000L20100,1000L100,1000L20050,950L40000,900Z", GetCffOutline(CffFont.Load(table), 2));

        static (double MinX, double MinY, double MaxX, double MaxY) GetCffBounds(CffFont font, int glyph)
        {
            var sink = new GlyphBoundsSink();
            var budget = new GlyphBudget(FontResourceLimits.Default);
            font.DecodeOutline(glyph, sink, ref budget);
            return (sink.MinX, sink.MinY, sink.MaxX, sink.MaxY);
        }

        static string GetCffOutline(CffFont font, int glyph)
        {
            var sink = new FontTestSupport.SvgPathSink();
            var budget = new GlyphBudget(FontResourceLimits.Default);
            font.DecodeOutline(glyph, sink, ref budget);
            return sink.ToString();
        }
    }

    [Fact]
    public void ASubsetWithoutHintingRemovesTheInstructionsOfTheCompositeGlyphs()
    {
        // Glyph 3 of the sample is a composite glyph with instructions: its two components, then 3 bytes of instructions
        var face = Font.Load(FontSamples.Deltas().Build()).Face;
        var hinted = GetGlyph(FontSubsetter.SubsetTrueType(face, [3], keepHinting: true), 3);
        var unhinted = GetGlyph(FontSubsetter.SubsetTrueType(face, [3], keepHinting: false), 3);
        Assert.Equal(0x0100, GetFlags(hinted, 10 + 6) & 0x0100);

        // Flags, glyph and two bytes of arguments; flags, glyph and two words of arguments: 24 bytes, a multiple of 4
        Assert.HasCount(24, unhinted);
        Assert.Equal(0, GetFlags(unhinted, 10) & 0x0100);
        Assert.Equal(0, GetFlags(unhinted, 10 + 6) & 0x0100);
        Assert.Equal(hinted.AsSpan(0, 16).ToArray(), unhinted.AsSpan(0, 16).ToArray());

        static int GetFlags(byte[] glyph, int position) => BinaryPrimitives.ReadUInt16BigEndian(glyph.AsSpan(position));

        // The subset has no character map, which the font code requires: its tables are read from its directory
        static byte[] GetGlyph(byte[] font, int glyph)
        {
            var glyf = GetTable(font, "glyf");
            var loca = GetTable(font, "loca");
            var start = BinaryPrimitives.ReadUInt32BigEndian(loca[(glyph * 4)..]);
            var end = BinaryPrimitives.ReadUInt32BigEndian(loca[((glyph + 1) * 4)..]);
            return glyf[(int)start..(int)end].ToArray();
        }

        static ReadOnlySpan<byte> GetTable(byte[] font, string tag)
        {
            var tableCount = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4));
            for (var i = 0; i < tableCount; i++)
            {
                var record = font.AsSpan(12 + (i * 16), 16);
                if (record[..4].SequenceEqual(Encoding.ASCII.GetBytes(tag)))
                    return font.AsSpan((int)BinaryPrimitives.ReadUInt32BigEndian(record[8..]), (int)BinaryPrimitives.ReadUInt32BigEndian(record[12..]));
            }

            throw new InvalidOperationException($"The font has no '{tag}' table.");
        }
    }

    [Fact]
    public void TheComponentsOfASubsetAreLimitedByTheLengthOfTheGlyphs()
    {
        // 100 glyphs with 1,400 components each
        var builder = FontSamples.Boxes();
        builder.UseLongLoca = true;
        var first = builder.Glyphs.Count;
        for (var i = 0; i < 100; i++)
        {
            var composite = FontGlyph.Composite(500, [.. Enumerable.Range(0, 1400).Select(component => new FontComponent { GlyphId = component % 2 == 0 ? FontSamples.BoxA : FontSamples.BoxB })]);
            composite.BoundsOverride = new FontBounds(0, 0, 100, 100);
            builder.AddGlyph(composite);
        }

        var data = builder.Build();
        var face = FontTestSupport.Load(builder).Face;
        var glyphs = Enumerable.Range(first, 100).ToArray();
        Assert.Equal([0, FontSamples.BoxA, FontSamples.BoxB, .. glyphs], FontSubsetter.GetClosure(face, glyphs).ToArray());
        Assert.HasCount((face.GlyphCount + 1) * 4, GetSfntTable(FontSubsetter.SubsetTrueType(face, glyphs), FontTags.Loca));

        // 50 glyphs with the data of the first one: their components do not fit in the table
        var glyf = GetSfntTable(data, FontTags.Glyf);
        var loca = GetSfntTable(data, FontTags.Loca);
        var start = BinaryPrimitives.ReadUInt32BigEndian(loca.AsSpan(first * 4));
        var end = BinaryPrimitives.ReadUInt32BigEndian(loca.AsSpan((first + 1) * 4));
        var tables = builder.BuildTables();
        tables["glyf"] = glyf[..(int)end];
        for (var glyph = first; glyph <= first + 100; glyph++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(loca.AsSpan(glyph * 4), (glyph - first) % 2 == 0 ? start : end);
        }

        tables["loca"] = loca;
        var overlapping = FontLoader.Load(FontBuilder.WriteSfnt(tables), new PooledFontEnvironment(FontResourceLimits.Default, 1024 * 1024))[0];
        Assert.HasCount(3 + 10, FontSubsetter.GetClosure(overlapping, glyphs[..10]));
        Assert.Throws<InvalidFontException>(() => FontSubsetter.GetClosure(overlapping, glyphs));
    }

    [Fact]
    public void ASubsetKeepsTheGlyphsOfTheClosureAndTheOthersAreEmpty()
    {
        var face = Font.Load(FixtureRoot.GetDirectory() / "fonts/noto-sans/NotoSans-Regular.subset.ttf").Face;
        var last = face.GlyphCount - 1;
        foreach (var glyphs in (int[][])[[], [0], [last], [1, 2, 3], [5, 40, last - 1, last], [.. Enumerable.Range(0, face.GlyphCount)]])
        {
            var closure = FontSubsetter.GetClosure(face, glyphs);
            var subset = FontSubsetter.SubsetTrueType(face, glyphs);
            var glyf = GetSfntTable(subset, FontTags.Glyf);
            var loca = GetSfntTable(subset, FontTags.Loca);
            Assert.HasCount((face.GlyphCount + 1) * 4, loca);
            Assert.Equal(glyf.Length, ReadOffset(loca, face.GlyphCount));
            Assert.Equal(glyphs.Contains(last), closure.Contains(last));

            for (var glyph = 0; glyph < face.GlyphCount; glyph++)
            {
                var start = ReadOffset(loca, glyph);
                var end = ReadOffset(loca, glyph + 1);
                if (closure.Contains(glyph))
                {
                    // The data of the glyph, padded to a multiple of 4 bytes
                    var original = GetOriginalGlyph(face, glyph);
                    Assert.Equal((original.Length + 3) & ~3, end - start);
                    Assert.Equal(original, glyf[start..(start + original.Length)]);
                    Assert.All(glyf[(start + original.Length)..end], value => Assert.Equal(0, value));
                }
                else
                {
                    // An empty glyph that starts where the next kept glyph starts, or at the end of the table
                    var next = closure.GetViewBetween(glyph, last).FirstOrDefault(-1);
                    Assert.Equal(next < 0 ? glyf.Length : ReadOffset(loca, next), start);
                    Assert.Equal(start, end);
                }
            }
        }

        static int ReadOffset(byte[] loca, int glyph) => (int)BinaryPrimitives.ReadUInt32BigEndian(loca.AsSpan(glyph * 4));
    }

    [Fact]
    public void ASubsetDoesNotCopyAGlyphShorterThanItsHeader()
    {
        // Glyph 1 has 9 bytes, glyph 2 has the data of the glyph H of the font
        var face = Font.Load(FixtureRoot.GetDirectory() / "fonts/noto-sans/NotoSans-Regular.subset.ttf").Face;
        var h = GetOriginalGlyph(face, face.MapCodePoint('H'));
        var tables = new SortedDictionary<uint, byte[]>();
        foreach (var tag in face.TableTags)
        {
            Assert.True(face.TryGetTable(tag, out var table));
            tables[tag] = table.ToArray();
        }

        tables[FontTags.Glyf] = [.. new byte[9], .. h];
        var loca = new byte[(face.GlyphCount + 1) * 4];
        BinaryPrimitives.WriteUInt32BigEndian(loca.AsSpan(2 * 4), 9);
        for (var glyph = 3; glyph <= face.GlyphCount; glyph++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(loca.AsSpan(glyph * 4), (uint)(9 + h.Length));
        }

        tables[FontTags.Loca] = loca;
        BinaryPrimitives.WriteInt16BigEndian(tables[FontTags.Head].AsSpan(50), 1);
        var truncated = Assert.Single(FontLoader.Load(FontSubsetter.WriteSfnt(0x00010000, tables), face.Data.Environment));

        var subset = FontSubsetter.SubsetTrueType(truncated, [1, 2]);

        var newLoca = GetSfntTable(subset, FontTags.Loca);
        var newGlyf = GetSfntTable(subset, FontTags.Glyf);
        Assert.Equal([0u, 0, 0, (uint)newGlyf.Length], Enumerable.Range(0, 4).Select(glyph => BinaryPrimitives.ReadUInt32BigEndian(newLoca.AsSpan(glyph * 4))));
        Assert.HasCount((h.Length + 3) & ~3, newGlyf);
        Assert.Equal(h, newGlyf[..h.Length]);
        Assert.Equal((uint)newGlyf.Length, BinaryPrimitives.ReadUInt32BigEndian(newLoca.AsSpan(face.GlyphCount * 4)));
    }

    [Fact]
    public void ASubsetOfACffFontWithOneGlyphKeepsItsGlyph()
    {
        var cff = new FontCffWriter();
        cff.CharStrings.Add(new FontCharstring().Op(FontCharstring.RMoveTo, 10, 0).Op(FontCharstring.RLineTo, 500, 0, 0, 600, -500, 0).Op(FontCharstring.EndChar).ToArray());
        var face = LoadCff(cff).Face;
        Assert.Equal(1, face.GlyphCount);
        Assert.True(face.TryGetTable(FontTags.Cff, out var original));

        foreach (var glyphs in (int[][])[[], [0], [1, 5]])
        {
            var subset = CffFont.Load(FontSubsetter.SubsetCff(face, glyphs, "Subset"));
            Assert.Equal(1, subset.GlyphCount);
            Assert.True(subset.IsCidKeyed);
            Assert.Equal("M10,0L510,0L510,600L10,600L10,0Z", GetCffOutline(subset, 0));
            Assert.Equal(GetCffOutline(CffFont.Load(original.Span), 0), GetCffOutline(subset, 0));
        }

        static string GetCffOutline(CffFont font, int glyph)
        {
            var sink = new FontTestSupport.SvgPathSink();
            var budget = new GlyphBudget(FontResourceLimits.Default);
            font.DecodeOutline(glyph, sink, ref budget);
            return sink.ToString();
        }
    }

    [Fact]
    public void ASubsetOfACffFontKeepsItsGlyphsAndTheOthersAreEndchar()
    {
        var face = Font.Load(FixtureRoot.GetDirectory() / "fonts/noto-sans-cjk/NotoSansCJKjp-Regular.subset.otf").Face;
        Assert.True(face.TryGetTable(FontTags.Cff, out var originalTable));
        var original = CffFont.Load(originalTable.Span);
        var last = face.GlyphCount - 1;
        var subset = CffFont.Load(FontSubsetter.SubsetCff(face, [3, 100, last], "Subset"));
        Assert.Equal(face.GlyphCount, subset.GlyphCount);
        for (var glyph = 0; glyph < face.GlyphCount; glyph++)
        {
            var expected = glyph is 0 or 3 or 100 || glyph == last ? GetCffOutline(original, glyph) : "";
            Assert.Equal(expected, GetCffOutline(subset, glyph));
        }

        Assert.NotEqual("", GetCffOutline(subset, last));

        static string GetCffOutline(CffFont font, int glyph)
        {
            var sink = new FontTestSupport.SvgPathSink();
            var budget = new GlyphBudget(FontResourceLimits.Default);
            font.DecodeOutline(glyph, sink, ref budget);
            return sink.ToString();
        }
    }

    [Fact]
    public void ASubsetOfACffFontHasTheUnitsOfTheFont()
    {
        string[] em1000 = ["0.001", "0", "0", "0.001", "0", "0"];
        string[] em2048 = ["0.00048828125", "0", "0", "0.00048828125", "0", "0"];
        string[] identity = ["1", "0", "0", "1", "0", "0"];
        string[] half = ["0.5", "0", "0", "0.5", "0", "0"];

        // The outlines are 300 units wide. The matrix of a font whose glyphs have names goes to the Top DICT only: in the
        // font DICT too, it would be applied twice.
        var named = new FontCffWriter();
        named.CharStrings.AddRange(CreateCffWithMatrices(topMatrix: null, null, null).CharStrings);
        AssertWidths(named, unitsPerEm: 1000, 0.3, 0.3);
        AssertWidths(named, unitsPerEm: 2048, 300 / 2048.0, 300 / 2048.0);
        named.FontMatrix = em2048;
        AssertWidths(named, unitsPerEm: 2048, 300 / 2048.0, 300 / 2048.0);
        named.FontMatrix = em1000;
        AssertWidths(named, unitsPerEm: 1000, 0.3, 0.3);

        // The matrices of a CID-keyed font stay where they are
        AssertWidths(CreateCffWithMatrices(em1000, identity, half), unitsPerEm: 1000, 0.3, 0.15);
        AssertWidths(CreateCffWithMatrices(em2048, null, half), unitsPerEm: 2048, 300 / 2048.0, 150 / 2048.0);
        AssertWidths(CreateCffWithMatrices(topMatrix: null, em1000, em1000), unitsPerEm: 1000, 0.3, 0.3);

        // The units of a font without matrix are the ones of its 'head' table
        AssertWidths(CreateCffWithMatrices(topMatrix: null, null, null), unitsPerEm: 1000, 0.3, 0.3);
        AssertWidths(CreateCffWithMatrices(topMatrix: null, null, null), unitsPerEm: 2048, 300 / 2048.0, 300 / 2048.0);
        AssertWidths(CreateCffWithMatrices(topMatrix: null, em2048, null), unitsPerEm: 2048, 300 / 2048.0, 300 / 2048.0);

        static void AssertWidths(FontCffWriter cff, int unitsPerEm, params ReadOnlySpan<double> expected)
        {
            var builder = new FontBuilder { CmapFormats = FontCmapFormats.Format4, UnitsPerEm = unitsPerEm };
            for (var i = 0; i < cff.CharStrings.Count; i++)
            {
                builder.AddGlyph(FontGlyph.Empty(500));
            }

            cff.Apply(builder);
            var face = Font.Load(builder.Build()).Face;
            Assert.Equal(unitsPerEm, face.UnitsPerEm);
            var subset = CffFont.Load(FontSubsetter.SubsetCff(face, [1, 2], "Subset"));
            for (var i = 0; i < expected.Length; i++)
            {
                var sink = new GlyphBoundsSink();
                var budget = new GlyphBudget(FontResourceLimits.Default);
                subset.DecodeOutline(i + 1, sink, ref budget);
                Assert.Equal(expected[i], sink.MaxX * subset.FontMatrix[0], tolerance: 1e-9);
            }
        }
    }

    [Fact]
    public void ASubsetOfACffFontIsBoundedByTheLimits()
    {
        // Every other glyph has the same charstring of 100,000 bytes: the subset would have 50 MB of charstrings, from a
        // font of 112 KB
        var cff = new FontCffWriter();
        cff.CharStrings.Add([14, .. new byte[99_999]]);
        for (var i = 0; i < 1000; i++)
        {
            cff.CharStrings.Add([]);
        }

        var table = cff.Write("Font");
        MakeEveryOtherObjectTheFirstOne(table, cff.WriteIndex(cff.CharStrings));
        var face = Load(cff, table, new FontResourceLimits { MaxFontBytes = 1_000_000 });
        var evenGlyphs = Enumerable.Range(0, 1000).Where(glyph => glyph % 2 == 0);
        Assert.Equal(1001, CffFont.Load(FontSubsetter.SubsetCff(face, evenGlyphs.Take(8), "Subset")).GlyphCount);
        var exception = Assert.Throws<FontResourceLimitException>(() => FontSubsetter.SubsetCff(face, evenGlyphs, "Subset"));
        Assert.Equal((FontResourceLimitKind.FontBytes, 1_000_000L), (exception.Kind, exception.Limit));

        // Each glyph draws 10,000 lines from a charstring of a few bytes: a glyph is under its limit, the 200 glyphs are
        // over the one of the font
        cff = new FontCffWriter();
        cff.LocalSubroutines[0].Add(Repeat(new FontCharstring().Op(FontCharstring.RLineTo, 1, 1).ToArray(), 100));
        cff.LocalSubroutines[0].Add(Repeat(new FontCharstring().Call(FontCharstring.CallSubr, 0, 2).ToArray(), 10));
        for (var i = 0; i < 200; i++)
        {
            cff.CharStrings.Add([.. new FontCharstring().Op(FontCharstring.RMoveTo, 0, 0).ToArray(), .. Repeat(new FontCharstring().Call(FontCharstring.CallSubr, 1, 2).ToArray(), 10), 14]);
        }

        table = cff.Write("Font");
        var limits = new FontResourceLimits { MaxGlyphComplexity = 50_000 };
        Assert.Equal(200, CffFont.Load(FontSubsetter.SubsetCff(Load(cff, table, limits), [1, 2], "Subset")).GlyphCount);
        exception = Assert.Throws<FontResourceLimitException>(() => FontSubsetter.SubsetCff(Load(cff, table, limits), Enumerable.Range(0, 200), "Subset"));
        Assert.Equal(FontResourceLimitKind.GlyphComplexity, exception.Kind);

        static byte[] Repeat(byte[] code, int count) => [.. Enumerable.Repeat(code, count).SelectMany(item => item)];

        static FontFace Load(FontCffWriter cff, byte[] table, FontResourceLimits limits)
        {
            var builder = new FontBuilder { CmapFormats = FontCmapFormats.Format4, UnitsPerEm = 1000 };
            for (var i = 0; i < cff.CharStrings.Count; i++)
            {
                builder.AddGlyph(FontGlyph.Empty(500));
            }

            cff.Apply(builder);
            builder.RawTables["CFF "] = table;
            return FontLoader.Load(builder.Build(), new PooledFontEnvironment(limits, 64 * 1024 * 1024))[0];
        }
    }

    [Theory]
    [InlineData("noto-sans-tai-tham/NotoSansTaiTham-Regular.ttf", "hinted", "25D873E13A18FC571176719B49D16C4CDDE9B92F160A976A63672D18EE46259A")]
    [InlineData("noto-sans-tai-tham/NotoSansTaiTham-Regular.ttf", "unhinted", "FDE62F276F00C68C7AA36DA6B4D2FADEBCFC2107269C45747CD1EA60AE31F0DD")]
    [InlineData("noto-sans-duployan/NotoSansDuployan-Regular.subset.ttf", "hinted", "35C1DCCF9EBF42E5BC707FD743451941140339C58727B13997D68303ABA7F236")]
    [InlineData("noto-sans-cjk/NotoSansCJKjp-Regular.subset.otf", "cff", "EA11B50248F1C433A7610295CF483C44722379F4C8958AE12FB08A7FE431E02D")]
    [InlineData("noto-sans-cff/NotoSans-Regular.subset.otf", "cff", "502E3ADD3A62E0A397FF3BEB0164AF4D438D1C089213E8841907E62B37D05AD2")]
    public void ASubsetIsTheSameAsBefore(string path, string mode, string expectedHash)
    {
        // The hashes of the subsets written before the subsetter visited only the kept glyphs, except the one of the font
        // whose glyphs have names (noto-sans-cff): its font DICT had a copy of the entries of the Top DICT
        var face = Font.Load(FixtureRoot.GetDirectory() / "fonts" / path).Face;
        int[] glyphs = [.. Enumerable.Range(0, face.GlyphCount).Where(glyph => glyph % 7 == 3), face.GlyphCount - 1];
        var subset = mode switch
        {
            "hinted" => FontSubsetter.SubsetTrueType(face, glyphs, keepHinting: true),
            "unhinted" => FontSubsetter.SubsetTrueType(face, glyphs, keepHinting: false),
            _ => FontSubsetter.SubsetCff(face, glyphs, "ABCDEF+Subset"),
        };

        Assert.Equal(expectedHash, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(subset)));
    }

    [Theory]
    [InlineData(700, "all", "04E440D622A069E5D0ACEE4165FC0EA5DC3174F7D305A6B9FC77A0ED0F1B468F")]
    [InlineData(700, "few", "69275C0C7D44D034E1B41A8178736325576DDB1905C1F283EC4CC25BE7647ADB")]
    [InlineData(700, "none", "8061253E7AC6180F779898600E2EEE604E0CCB0FDC0436D512FFA9345BA3D7BD")]
    [InlineData(400, "few", "A9039D07D59250B7E46C46331275F4AE6B3403889095F6E089A503AE65D890C8")]
    public void ASubsetOfAnInstanceOfACff2FontIsTheSameAsBefore(int weight, string selection, string expectedHash)
    {
        // The hashes of the subsets written when each charstring had its own array
        var face = Font.Load(FixtureRoot.GetDirectory() / "fonts/noto-sans-cjk-variable/NotoSansCJKjp-Variable.subset.otf").Face.WithCoordinates([weight << 16]);
        Assert.Equal(FontOutlineKind.Cff2, face.Outlines);
        int[] glyphs = selection switch
        {
            "all" => [.. Enumerable.Range(0, face.GlyphCount)],
            "few" => [.. Enumerable.Range(0, face.GlyphCount).Where(glyph => glyph % 50 == 5)],
            _ => [],
        };

        var subset = FontSubsetter.SubsetCff(face, glyphs, "ABCDEF+Subset");
        Assert.Equal(face.GlyphCount, CffFont.Load(subset).GlyphCount);
        Assert.Equal(expectedHash, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(subset)));
    }

    [Theory]
    [InlineData("fonts/noto-sans-variable/NotoSans-Variable.subset.ttf", "none", "B78B8DB45BD65CA2ECF560377441236B61C53982792B7505ECB36E71705D03F1")]
    [InlineData("fonts/noto-sans-variable/NotoSans-Variable.subset.ttf", "first", "B78B8DB45BD65CA2ECF560377441236B61C53982792B7505ECB36E71705D03F1")]
    [InlineData("fonts/noto-sans-variable/NotoSans-Variable.subset.ttf", "last", "20DE44812DA2220503465C513FA1BD422F0B3CB4C7E1C3D5067AEFE18459A0EB")]
    [InlineData("fonts/noto-sans-variable/NotoSans-Variable.subset.ttf", "few", "08E4423FB9BCBF9606D563EA6F5B8A8827C362667AD8C91B656E2A1F12B727E7")]
    [InlineData("fonts/noto-sans-variable/NotoSans-Variable.subset.ttf", "all", "F96A4DBB0E3A3203BAEB6CC727E526B9258C2AD18046D12B51223347AD36DC22")]
    [InlineData("font-suites/truetype-hinting/Roboto-Variable.ttf", "none", "7A72B1C3F94134275798C3CC1A16FAC3BDBCDE7BDC383566544D2CD6A07DF74B")]
    [InlineData("font-suites/truetype-hinting/Roboto-Variable.ttf", "first", "7A72B1C3F94134275798C3CC1A16FAC3BDBCDE7BDC383566544D2CD6A07DF74B")]
    [InlineData("font-suites/truetype-hinting/Roboto-Variable.ttf", "last", "0DB221F1DE21857A07D60D2032A4C38D8A60A81803803D69926AB76E9016084C")]
    [InlineData("font-suites/truetype-hinting/Roboto-Variable.ttf", "few", "DD0DF13A22D2D8C1F23430403D6533DCF3414196E4E68F20946E4E0B51D88469")]
    [InlineData("font-suites/truetype-hinting/Roboto-Variable.ttf", "all", "CBFFDCEA7F82F36648D4AF294077245981565415A0395233BFF81CD391821510")]
    public void ASubsetOfAnInstanceOfATrueTypeFontIsTheSameAsBefore(string path, string selection, string expectedHash)
    {
        // The glyphs are those of the subsets written when the writer visited every glyph of the font
        var root = Font.Load(FixtureRoot.GetDirectory() / path).Face;
        var coordinates = new int[root.Axes.Length];
        for (var i = 0; i < coordinates.Length; i++)
        {
            coordinates[i] = root.Axes[i].Tag == ShapingFeature.ToTag("wght") ? 700 << 16 : root.Axes[i].Default;
        }

        var face = root.WithCoordinates(coordinates);
        Assert.NotNull(face.Instance);
        int[] glyphs = selection switch
        {
            "all" => [.. Enumerable.Range(0, face.GlyphCount)],
            "few" => [.. Enumerable.Range(0, face.GlyphCount).Where(glyph => glyph % 20 == 5)],
            "last" => [face.GlyphCount - 1],
            "first" => [0],
            _ => [],
        };

        var subset = FontSubsetter.SubsetTrueType(face, glyphs);
        Assert.Equal(expectedHash, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(subset)));

        // The glyphs that are not kept are empty, and the last offset is the end of the table
        var closure = FontSubsetter.GetClosure(face, glyphs);
        var loca = GetSfntTable(subset, FontTags.Loca);
        Assert.HasCount((face.GlyphCount + 1) * 4, loca);
        Assert.Equal(GetSfntTable(subset, FontTags.Glyf).Length, BinaryPrimitives.ReadInt32BigEndian(loca.AsSpan(face.GlyphCount * 4)));
        for (var glyph = 0; glyph < face.GlyphCount; glyph++)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(loca.AsSpan((glyph + 1) * 4)) - BinaryPrimitives.ReadInt32BigEndian(loca.AsSpan(glyph * 4));
            Assert.True(length >= 0);
            Assert.True(length == 0 || closure.Contains(glyph));
        }
    }

    [Theory]
    [InlineData(900, 200, 0, "850 -230 12 | 900 9 75 265 850 -230 12 520 710 | 0 -120 80")]
    [InlineData(250, 75, 0, "790 -195 0 | 250 3 48 250 790 -195 0 500 700 | 0 -100 45")]
    [InlineData(400, 100, -9.5, "800 -200 0 | 400 5 50 250 800 -200 0 500 700 | -9.5 -100 50")]
    [InlineData(400, 100, 12, "800 -200 0 | 400 5 50 250 800 -200 0 500 700 | 12 -100 50")]
    public void ASubsetOfAnInstanceHasTheMetricsOfTheInstance(int weight, int width, double slant, string expected)
    {
        // The fields of hhea, OS/2 and post are those hb-subset writes for the instance
        var builder = FontSamples.Variable();
        builder.Axes.Add(new FontAxisDefinition("slnt", -20, 0, 20, "Slant"));
        builder.NamedInstances.Clear();
        foreach (var glyph in builder.Glyphs)
        {
            glyph.Variations.Clear();
        }

        foreach (var store in new[] { builder.AdvanceVariations!, builder.MetricVariations! })
        {
            for (var i = 0; i < store.Regions.Count; i++)
            {
                store.Regions[i] = new FontVariationRegion([.. store.Regions[i].Axes, (0, 0, 0)]);
            }
        }

        var face = FontTestSupport.Load(builder).Face.WithCoordinates([weight << 16, width << 16, (int)(slant * 65536)]);
        Assert.NotNull(face.Instance);
        var subset = FontSubsetter.SubsetTrueType(face, [FontSamples.VariableA]);
        var hhea = GetSfntTable(subset, FontTags.Hhea);
        var os2 = GetSfntTable(subset, FontTags.Os2);
        var post = GetSfntTable(subset, FontTags.Post);
        var actual = string.Create(
            CultureInfo.InvariantCulture,
            $"{Read(hhea, 4)} {Read(hhea, 6)} {Read(hhea, 8)} | {Read(os2, 4)} {Read(os2, 6)} {Read(os2, 26)} {Read(os2, 28)} {Read(os2, 68)} {Read(os2, 70)} {Read(os2, 72)} {Read(os2, 86)} {Read(os2, 88)} | {BinaryPrimitives.ReadInt32BigEndian(post.AsSpan(4)) / 65536.0} {Read(post, 8)} {Read(post, 10)}");
        Assert.Equal(expected, actual);

        // The face of the subset has the metrics of the instance
        var written = LoadSubset(subset, face);
        Assert.Null(written.Instance);
        Assert.Empty(written.Axes.ToArray());
        Assert.Equal(face.Weight, written.Weight);
        Assert.Equal((face.TypoAscender, face.TypoDescender, face.TypoLineGap), (written.TypoAscender, written.TypoDescender, written.TypoLineGap));
        Assert.Equal((face.HorizontalAscender, face.HorizontalDescender, face.HorizontalLineGap), (written.HorizontalAscender, written.HorizontalDescender, written.HorizontalLineGap));
        Assert.Equal((face.WinAscent, face.WinDescent, face.XHeight, face.CapHeight), (written.WinAscent, written.WinDescent, written.XHeight, written.CapHeight));
        Assert.Equal((face.UnderlinePosition, face.UnderlineThickness, face.StrikeoutPosition, face.StrikeoutSize), (written.UnderlinePosition, written.UnderlineThickness, written.StrikeoutPosition, written.StrikeoutSize));
        Assert.Equal((face.SubscriptYOffset, face.SuperscriptYOffset), (written.SubscriptYOffset, written.SuperscriptYOffset));

        static int Read(byte[] table, int offset) => BinaryPrimitives.ReadInt16BigEndian(table.AsSpan(offset));
    }

    [Fact]
    public void TheMetricsOfASubsetOfAnInstanceStayInTheRangeOfTheirFields()
    {
        // The Windows metrics are not signed; the axes of a font older than the registered axes are multiples of the normal
        // weight and width, which are not classes
        var builder = FontSamples.Variable();
        builder.Axes.Clear();
        builder.Axes.Add(new FontAxisDefinition("wght", 0.5, 1, 3, "Weight"));
        builder.Axes.Add(new FontAxisDefinition("wdth", 0.5, 1, 2, "Width"));
        builder.NamedInstances.Clear();
        var store = new FontVariationStore();
        store.Regions.Add(new FontVariationRegion((0, 1, 1), (0, 0, 0)));
        store.Subtables.Add(new FontVariationSubtable { Regions = [0], UseLongDeltas = true });
        store.Subtables[0].Items.AddRange([[-100_000], [100_000]]);
        builder.MetricVariations = store;
        builder.MetricVariationItems.Clear();
        builder.MetricVariationItems["hasc"] = (0, 1);
        builder.MetricVariationItems["hcla"] = (0, 0);
        builder.MetricVariationItems["hcld"] = (0, 1);
        builder.MetricVariationItems["hdsc"] = (0, 0);
        var face = FontTestSupport.Load(builder).Face.WithCoordinates([3 << 16, 2 << 16]);
        var subset = FontSubsetter.SubsetTrueType(face, [FontSamples.VariableA]);
        var written = LoadSubset(subset, face);
        Assert.Equal((short.MaxValue, short.MinValue, 0, ushort.MaxValue), (written.HorizontalAscender, written.HorizontalDescender, written.WinAscent, written.WinDescent));
        Assert.Equal((400, 5), (written.Weight, written.WidthClass));
    }

    [Fact]
    public void TheGlyphsOfASubsetOfAnInstanceShareABudget()
    {
        // A square doubled ten times (1,024 squares), and 100 glyphs made of it: each glyph is within the limit of a
        // glyph, but all of them together exceed the budget of the font, the limit of a glyph plus 64 operations per
        // byte of the font.
        var builder = FontSamples.Variable();
        var previous = builder.AddGlyph(FontGlyph.Rectangle(500, 0, 0, 10, 10));
        for (var level = 0; level < 10; level++)
        {
            var composite = FontGlyph.Composite(500, new FontComponent { GlyphId = previous }, new FontComponent { GlyphId = previous, Argument1 = 1 });
            composite.BoundsOverride = new FontBounds(0, 0, 30, 10);
            previous = builder.AddGlyph(composite);
        }

        var users = new List<int>();
        for (var i = 0; i < 100; i++)
        {
            users.Add(builder.AddGlyph(FontGlyph.Composite(500, new FontComponent { GlyphId = previous, Argument2 = i })));
        }

        var environment = new PooledFontEnvironment(new FontResourceLimits { MaxGlyphComplexity = 50_000 }, 64 * 1024 * 1024);
        var face = FontLoader.Load(builder.Build(), environment)[0];
        face = face.WithCoordinates([700 << 16, 100 << 16]);
        Assert.NotNull(face.Instance);

        // One of them is written: 1,024 squares of 4 points, each a contour of 5 bytes of flags and coordinates at least.
        var loca = GetSfntTable(FontSubsetter.SubsetTrueType(face, [users[0]]), FontTags.Loca);
        var length = BinaryPrimitives.ReadInt32BigEndian(loca.AsSpan((users[0] + 1) * 4)) - BinaryPrimitives.ReadInt32BigEndian(loca.AsSpan(users[0] * 4));
        Assert.True(length > 1024 * 5, $"{length} bytes");

        var exception = Assert.Throws<FontResourceLimitException>(() => FontSubsetter.SubsetTrueType(face, users));
        Assert.Equal(FontResourceLimitKind.GlyphComplexity, exception.Kind);
        Assert.Equal(50_000 + (64L * face.Data.RawBytes.Length), exception.Limit);
    }

    /// <summary>Loads a subset, which has no character map: it is given the one of its font.</summary>
    private static FontFace LoadSubset(byte[] subset, FontFace font)
    {
        var tables = new SortedDictionary<uint, byte[]>();
        for (var i = 0; i < BinaryPrimitives.ReadUInt16BigEndian(subset.AsSpan(4)); i++)
        {
            var tag = BinaryPrimitives.ReadUInt32BigEndian(subset.AsSpan(12 + (i * 16)));
            tables[tag] = GetSfntTable(subset, tag);
        }

        Assert.True(font.TryGetTable(FontTags.Cmap, out var cmap));
        tables[FontTags.Cmap] = cmap.ToArray();
        return Font.Load(FontSubsetter.WriteSfnt(FontTags.TrueType, tables)).Face;
    }

    /// <summary>Gets a table of a font file from its directory.</summary>
    private static byte[] GetSfntTable(byte[] font, uint tag)
    {
        var tableCount = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4));
        for (var i = 0; i < tableCount; i++)
        {
            var record = font.AsSpan(12 + (i * 16), 16);
            if (BinaryPrimitives.ReadUInt32BigEndian(record) == tag)
                return font.AsSpan((int)BinaryPrimitives.ReadUInt32BigEndian(record[8..]), (int)BinaryPrimitives.ReadUInt32BigEndian(record[12..])).ToArray();
        }

        throw new InvalidOperationException($"The font has no '{FontTags.Format(tag)}' table.");
    }

    /// <summary>Gets the data of a glyph of a face with TrueType outlines.</summary>
    private static byte[] GetOriginalGlyph(FontFace face, int glyph)
    {
        Assert.True(face.TryGetTable(FontTags.Glyf, out var glyf));
        Assert.True(face.TryGetTable(FontTags.Loca, out var loca));
        Assert.True(face.TryGetTable(FontTags.Head, out var head));
        var (start, end) = BinaryPrimitives.ReadInt16BigEndian(head.Span[50..]) != 0
            ? ((int)BinaryPrimitives.ReadUInt32BigEndian(loca.Span[(glyph * 4)..]), (int)BinaryPrimitives.ReadUInt32BigEndian(loca.Span[((glyph + 1) * 4)..]))
            : (BinaryPrimitives.ReadUInt16BigEndian(loca.Span[(glyph * 2)..]) * 2, BinaryPrimitives.ReadUInt16BigEndian(loca.Span[((glyph + 1) * 2)..]) * 2);
        return glyf.Span[start..end].ToArray();
    }

    [Fact]
    public void TheHintsOfACffFontFitItsStemsToThePixels()
    {
        // Glyph 3: a ghost edge at 0 (the baseline zone), and the stems 224 to 297 and 658 to 733 (the top of the
        // second one in the zone 733 to 747). At 12 pixels per em (0.012 pixel per unit, under the blue scale: no
        // overshoot), the edges go to 0, 2.688 -> 3 (with a width of 1 pixel: 4), and 8.796 -> 9 (733 -> 8.796, the
        // zone flat at 9; the stem 0.9 -> 1 pixel thick from 8).
        var face = Font.Load(FixtureRoot.GetDirectory() / "fonts/noto-sans-cjk-kr/NotoSansCJKkr-Regular.letters.otf").Face;
        using var scratch = new GlyphScratch(face.Data.Environment.CreateAllocator("test"));
        using var hinter = GlyphHinter.Create(face, 12, GlyphHinting.Full, scratch, face.Data.Environment.CreateAllocator("hinter"));
        Assert.Equal(GlyphHinting.Full, hinter.Hinting);
        var unhinted = new PointRecorder();
        var budget = new GlyphBudget(FontResourceLimits.Default);
        face.DecodeOutline(3, unhinted, scratch, ref budget);
        var hinted = new PointRecorder();
        budget = new GlyphBudget(FontResourceLimits.Default);
        var advance = hinter.DecodeOutline(3, hinted, scratch, ref budget);
        Assert.Equal(Math.Round(face.GetAdvanceWidth(3) * 12.0 / face.UnitsPerEm, MidpointRounding.AwayFromZero), advance);
        Assert.HasCount(unhinted.Points.Count, hinted.Points);
        var scale = 12.0 / face.UnitsPerEm;
        var edges = new Dictionary<double, double> { [0] = 0, [224] = 3, [297] = 4, [658] = 8, [733] = 9 };
        var checkedEdges = 0;
        for (var i = 0; i < hinted.Points.Count; i++)
        {
            // The horizontal coordinates do not change.
            Assert.Equal(unhinted.Points[i].X, hinted.Points[i].X);
            if (edges.TryGetValue(unhinted.Points[i].Y, out var pixels))
            {
                Assert.Equal(pixels, hinted.Points[i].Y * scale, 1e-9);
                checkedEdges++;
            }
        }

        Assert.True(checkedEdges >= 8, $"{checkedEdges} points on the edges");

        // Above the blue scale (39.625 pixels per em), an overshoot keeps at least a pixel: at 50 pixels the round
        // bottom of glyph 2 (-13, in the zone -13 to 0) is a pixel under the baseline.
        using var large = GlyphHinter.Create(face, 50, GlyphHinting.Full, scratch, face.Data.Environment.CreateAllocator("hinter"));
        var bottom = new PointRecorder();
        budget = new GlyphBudget(FontResourceLimits.Default);
        large.DecodeOutline(2, bottom, scratch, ref budget);
        Assert.Equal(-1, bottom.Points.Min(point => point.Y) * 50 / face.UnitsPerEm, 1e-9);
    }

    [Fact]
    public void AContourThatClosesWithACurveEndsWhereItStarted()
    {
        // The stems 0 to 100 and 550 to 650; the contour starts at (0, 0) with the first one, and its last curve comes
        // back to (0, 0) with the second one, whose map would place the height 0 elsewhere (0.15 pixel lower at 13
        // pixels per em).
        var font = new FontBuilder { FamilyName = "Meziantou Hint Masks", PostScriptName = "MeziantouHintMasks-Regular", UnitsPerEm = 1000, CmapFormats = FontCmapFormats.Format4 };
        var cff = new FontCffWriter();
        font.AddGlyph(FontGlyph.Empty(500), -1);
        cff.CharStrings.Add(new FontCharstring().Op(FontCharstring.EndChar).ToArray());
        font.AddGlyph(FontGlyph.Empty(600), 'A');
        cff.CharStrings.Add(new FontCharstring()
            .Op(FontCharstring.HStemHM, 0, 100, 450, 100)
            .Op(FontCharstring.HintMask).Raw(0x80)
            .Op(FontCharstring.RMoveTo, 0, 0)
            .Op(FontCharstring.RLineTo, 500, 0, 0, 600)
            .Op(FontCharstring.HintMask).Raw(0x40)
            .Op(FontCharstring.RRCurveTo, -250, 0, -250, -300, 0, -300)
            .Op(FontCharstring.EndChar)
            .ToArray());
        cff.Apply(font);
        var face = FontTestSupport.Load(font).Face;
        using var scratch = new GlyphScratch(face.Data.Environment.CreateAllocator("test"));
        using var hinter = GlyphHinter.Create(face, 13, GlyphHinting.Full, scratch, face.Data.Environment.CreateAllocator("hinter"));
        var hinted = new PointRecorder();
        var budget = new GlyphBudget(FontResourceLimits.Default);
        hinter.DecodeOutline(1, hinted, scratch, ref budget);
        Assert.Equal(hinted.Points[0], hinted.Points[^1]);
    }

    private static string GetHints(FontFace face, int glyph)
    {
        var recorder = new HintRecorder();
        var budget = new GlyphBudget(FontResourceLimits.Default);
        using var scratch = new GlyphScratch(face.Data.Environment.CreateAllocator("test"));
        face.DecodeOutline(glyph, recorder, scratch, ref budget);
        return recorder.Hints;
    }

    /// <summary>Records the outline of a glyph as an SVG path, and its hints as fontTools writes them.</summary>
    private sealed class HintRecorder : OutlineSink, ICffHintSink
    {
        private readonly StringBuilder _stems = new();
        private readonly StringBuilder _masks = new();

        public FontTestSupport.SvgPathSink Outline { get; } = new();

        public string Hints => (_stems.ToString() + _masks.ToString()).TrimEnd();

        public void AddStem(bool isHorizontal, double edge, double width) => _stems.Append(CultureInfo.InvariantCulture, $"{(isHorizontal ? 'H' : 'V')}{edge}/{width} ");

        public void SetMask(ReadOnlySpan<byte> mask, bool isCounterMask) => _masks.Append(isCounterMask ? 'C' : 'M').Append(Convert.ToHexStringLower(mask)).Append(' ');

        public override void MoveTo(double x, double y) => Outline.MoveTo(x, y);

        public override void LineTo(double x, double y) => Outline.LineTo(x, y);

        public override void QuadraticTo(double controlX, double controlY, double x, double y) => Outline.QuadraticTo(controlX, controlY, x, y);

        public override void CubicTo(double control1X, double control1Y, double control2X, double control2Y, double x, double y) => Outline.CubicTo(control1X, control1Y, control2X, control2Y, x, y);

        public override void Close() => Outline.Close();
    }

    /// <summary>Records the points of an outline, in order.</summary>
    [Fact]
    public void LightHintingFitsTheStemsOfAGlyphWithManyEdges()
    {
        // 2,000 bars 2 units thick, 2 units apart, from 1 to 8,003 units: 4,000 edges. At 8 pixels for 16 units, a
        // bar is a pixel thick and starts half a pixel above a pixel: its stem is centered on whole pixels, which moves
        // every point up by half a pixel (one unit). The edges, the stems and the coordinates are found by sorts and
        // binary searches: a glyph of many edges is not quadratic.
        var builder = new FontBuilder { UnitsPerEm = 16, XHeight = 0, CapHeight = 0, CmapFormats = FontCmapFormats.Format4 };
        builder.AddGlyph(FontGlyph.Empty(16));
        var bars = new (int X, int Y)[2000][];
        for (var i = 0; i < bars.Length; i++)
        {
            var bottom = (4 * i) + 1;
            bars[i] = [(0, bottom), (0, bottom + 2), (10, bottom + 2), (10, bottom)];
        }

        var glyph = builder.AddGlyph(FontGlyph.Polygons(16, bars));
        var face = FontTestSupport.Load(builder).Face;
        using var scratch = new GlyphScratch(face.Data.Environment.CreateAllocator("test"));
        using var hinter = GlyphHinter.Create(face, 8, GlyphHinting.Light, scratch, face.Data.Environment.CreateAllocator("hinter"));
        Assert.Equal(GlyphHinting.Light, hinter.Hinting);
        var unhinted = new PointRecorder();
        var budget = new GlyphBudget(FontResourceLimits.Default);
        face.DecodeOutline(glyph, unhinted, scratch, ref budget);
        var hinted = new PointRecorder();
        budget = new GlyphBudget(FontResourceLimits.Default);
        hinter.DecodeOutline(glyph, hinted, scratch, ref budget);
        Assert.HasCount(unhinted.Points.Count, hinted.Points);
        Assert.Equal(unhinted.Points.Select(point => (point.X, point.Y + 1)), hinted.Points);
    }

    private sealed class PointRecorder : OutlineSink
    {
        public List<(double X, double Y)> Points { get; } = [];

        public override void MoveTo(double x, double y) => Points.Add((x, y));

        public override void LineTo(double x, double y) => Points.Add((x, y));

        public override void QuadraticTo(double controlX, double controlY, double x, double y) => Points.AddRange([(controlX, controlY), (x, y)]);

        public override void CubicTo(double control1X, double control1Y, double control2X, double control2Y, double x, double y) => Points.AddRange([(control1X, control1Y), (control2X, control2Y), (x, y)]);

        public override void Close()
        {
        }
    }

    [Fact]
    public void TrueTypeGlyphOutlinesReadTheGlyfTable()
    {
        var face = Font.Load(FixtureRoot.GetDirectory() / "fonts/noto-sans/NotoSans-Regular.subset.ttf").Face;
        Assert.True(face.TryGetTable(FontTags.Glyf, out var glyf));
        Assert.True(face.TryGetTable(FontTags.Loca, out var loca));
        Assert.True(face.TryGetTable(FontTags.Head, out var head));
        Assert.True(face.TryGetTable(FontTags.Hhea, out var hhea));
        Assert.True(face.TryGetTable(FontTags.Hmtx, out var hmtx));
        var hasLongLocations = BinaryPrimitives.ReadInt16BigEndian(head.Span[50..]) != 0;
        var metricCount = BinaryPrimitives.ReadUInt16BigEndian(hhea.Span[34..]);

        var outlines = new TrueTypeGlyphOutlines(glyf, loca, hasLongLocations, face.GlyphCount, hmtx, metricCount);

        Assert.Equal(face.GlyphCount, outlines.GlyphCount);
        Assert.Equal("", GetOutline(outlines, face.GlyphCount));
        for (var glyph = 0; glyph < face.GlyphCount; glyph++)
        {
            Assert.Equal(GetFaceOutline(face, glyph), GetOutline(outlines, glyph));
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => new TrueTypeGlyphOutlines(glyf, loca, hasLongLocations, -1));

        static string GetOutline(TrueTypeGlyphOutlines outlines, int glyph)
        {
            var sink = new FontTestSupport.SvgPathSink();
            using var scratch = new GlyphScratch(AllocationScope.Create(configuration: null, "FontTests"));
            var budget = new GlyphBudget(FontResourceLimits.Default);
            outlines.DecodeOutline(glyph, sink, scratch, ref budget);
            return sink.ToString();
        }
    }

    private static string GetFaceOutline(FontFace face, int glyph)
    {
        var sink = new FontTestSupport.SvgPathSink();
        using var scratch = new GlyphScratch(AllocationScope.Create(configuration: null, "FontTests"));
        var budget = new GlyphBudget(FontResourceLimits.Default);
        face.DecodeOutline(glyph, sink, scratch, ref budget);
        return sink.ToString();
    }

    [Fact]
    public void TheAfmFilesOfTheStandardFontsAreRead()
    {
        // The library embeds the metrics of the files of Core14_AFMs.zip in a binary form, with the notice their license
        // requires; the test project embeds the files themselves (src/Meziantou.Framework.Fonts/Afm/StandardFonts).
        Assert.HasCount(14, AfmFontMetrics.StandardFontNames);
        using (var notice = typeof(AfmFontMetrics).Assembly.GetManifestResourceStream("Meziantou.Framework.Fonts.Afm.MustRead.html"))
        {
            Assert.NotNull(notice);
        }

        var fonts = new Dictionary<string, AfmFontMetrics>(StringComparer.Ordinal);
        foreach (var name in AfmFontMetrics.StandardFontNames)
        {
            var text = Encoding.Latin1.GetString(ReadStandardFontFile(name));
            var metrics = AfmFontMetrics.GetStandardFont(name)!;
            fonts.Add(name, metrics);
            Assert.Same(metrics, AfmFontMetrics.GetStandardFont(name));
            Assert.Contains("\r\n", text, StringComparison.Ordinal);
            Assert.Equal("4.1", metrics.FormatVersion);
            Assert.Equal(name, metrics.FontName);
            Assert.NotNull(metrics.FontBBox);
            Assert.NotNull(metrics.Horizontal);
            Assert.Null(metrics.Vertical);

            // The counts the file announces are the entries it has.
            Assert.HasCount(GetAnnouncedCount(text, "StartCharMetrics"), metrics.CharacterMetrics);
            Assert.HasCount(GetAnnouncedCount(text, "StartKernPairs"), metrics.KerningPairs);
            Assert.All(metrics.CharacterMetrics, character =>
            {
                Assert.NotNull(character.Name);
                Assert.NotNull(character.Width);
                Assert.NotNull(character.BoundingBox);
                Assert.Same(character, metrics.GetCharacter(character.Name));
            });
            Assert.All(metrics.KerningPairs, pair => Assert.True(pair.First is not null && pair.Second is not null && metrics.GetCharacter(pair.First) is not null && metrics.GetCharacter(pair.Second) is not null));
        }

        var helvetica = fonts["Helvetica"];
        Assert.Equal("Helvetica", helvetica.FamilyName);
        Assert.Equal("Medium", helvetica.Weight);
        Assert.Equal("002.000", helvetica.Version);
        Assert.Equal("AdobeStandardEncoding", helvetica.EncodingScheme);
        Assert.Equal("ExtendedRoman", helvetica.CharacterSet);
        Assert.Equal(new AfmBox(-166, -225, 1000, 931), helvetica.FontBBox);
        Assert.Equal(718, helvetica.CapHeight);
        Assert.Equal(523, helvetica.XHeight);
        Assert.Equal(-207, helvetica.Descender);
        Assert.Equal(88, helvetica.StdVW);
        Assert.Equal(-100, helvetica.Horizontal?.UnderlinePosition);
        Assert.Equal(50, helvetica.Horizontal?.UnderlineThickness);
        Assert.Equal(0, helvetica.Horizontal?.ItalicAngle);
        Assert.False(helvetica.Horizontal?.IsFixedPitch);
        Assert.Contains("Helvetica is a trademark of Linotype-Hell AG", helvetica.Notice);
        Assert.Equal(new AfmVector(667, 0), helvetica.GetWidth("A"));
        Assert.Equal(new AfmVector(278, 0), helvetica.GetCharacterByCode(32)?.Width);
        Assert.Equal([new AfmLigature("i", "fi"), new AfmLigature("l", "fl")], helvetica.GetCharacter("f")?.Ligatures);
        Assert.Equal(new AfmBox(13, 0, 266, 901), helvetica.GetCharacter("Idieresis")?.BoundingBox);
        Assert.Equal(-1, helvetica.GetCharacter("Idieresis")?.Code);
        Assert.Equal(new AfmVector(-70, 0), helvetica.GetKerning("A", "V"));
        Assert.Equal(new AfmVector(-120, 0), helvetica.GetKerning("T", "o"));
        Assert.Equal(new AfmVector(-70, 0), helvetica.GetKerning(65, 86));

        Assert.True(fonts["Courier"].Horizontal?.IsFixedPitch);
        Assert.Equal(new AfmBox(-23, -250, 715, 805), fonts["Courier"].FontBBox);
        Assert.All(fonts["Courier"].CharacterMetrics, character => Assert.Equal(new AfmVector(600, 0), character.Width));
        Assert.Equal(new AfmBox(-168, -218, 1000, 898), fonts["Times-Roman"].FontBBox);
        Assert.Equal(450, fonts["Times-Roman"].XHeight);
        Assert.Equal("FontSpecific", fonts["Symbol"].EncodingScheme);
        Assert.Equal("Special", fonts["Symbol"].CharacterSet);
        Assert.Equal("alpha", fonts["Symbol"].GetCharacterByCode(97)?.Name);
        Assert.Equal(new AfmVector(631, 0), fonts["Symbol"].GetWidth("alpha"));
        Assert.HasCount(202, fonts["ZapfDingbats"].CharacterMetrics);
        Assert.Null(AfmFontMetrics.GetStandardFont("Arial"));
        Assert.Null(AfmFontMetrics.GetStandardFont("helvetica"));

        static int GetAnnouncedCount(string text, string key)
        {
            var line = text.Split("\r\n").SingleOrDefault(line => line.StartsWith(key + " ", StringComparison.Ordinal));
            return line is null ? 0 : int.Parse(line.AsSpan(key.Length + 1), CultureInfo.InvariantCulture);
        }
    }

    [Fact]
    public void TheStandardFontsHaveTheMetricsOfTheirAfmFiles()
    {
        // The binary form of the library (tools/Meziantou.Framework.Fonts.StandardFonts.Generator) gives every value
        // that reading the AFM files gives: every public property, compared member by member.
        foreach (var name in AfmFontMetrics.StandardFontNames)
        {
            var expected = AfmFontMetrics.Load(ReadStandardFontFile(name));
            var actual = AfmFontMetrics.GetStandardFont(name)!;
            AssertSameValues(expected, actual, name);

            foreach (var character in expected.CharacterMetrics)
            {
                Assert.Equal(character.Code, actual.GetCharacter(character.Name!)?.Code);
                Assert.Equal(expected.GetCharacterByCode(character.Code)?.Name, actual.GetCharacterByCode(character.Code)?.Name);
                Assert.Equal(expected.GetWidth(character.Name!), actual.GetWidth(character.Name!));
            }

            foreach (var pair in expected.KerningPairs)
            {
                Assert.Equal(expected.GetKerning(pair.First!, pair.Second!), actual.GetKerning(pair.First!, pair.Second!));
                Assert.Equal(expected.GetKerning(pair.FirstCode ?? -1, pair.SecondCode ?? -1), actual.GetKerning(pair.FirstCode ?? -1, pair.SecondCode ?? -1));
            }
        }

        static void AssertSameValues(object? expected, object? actual, string path)
        {
            if (expected is null || actual is null)
            {
                Assert.True(expected is null && actual is null, path);
                return;
            }

            Assert.Equal(expected.GetType().IsValueType, actual.GetType().IsValueType, path);
            if (expected is string || expected.GetType().IsValueType)
            {
                Assert.True(Equals(expected, actual), $"{path}: '{expected}' and '{actual}'");
            }
            else if (expected is System.Collections.IEnumerable expectedItems)
            {
                var expectedList = expectedItems.Cast<object?>().ToList();
                var actualList = ((System.Collections.IEnumerable)actual).Cast<object?>().ToList();
                Assert.HasCount(expectedList.Count, actualList, path);
                for (var i = 0; i < expectedList.Count; i++)
                {
                    AssertSameValues(expectedList[i], actualList[i], path + "[" + i.ToString(CultureInfo.InvariantCulture) + "]");
                }
            }
            else
            {
                Assert.Equal(expected.GetType(), actual.GetType(), path);
                foreach (var property in expected.GetType().GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
                {
                    AssertSameValues(property.GetValue(expected), property.GetValue(actual), path + "." + property.Name);
                }
            }
        }
    }

    // The AFM files of the standard fonts, which the test project embeds (see the project file)
    private static byte[] ReadStandardFontFile(string fontName)
    {
        using var stream = typeof(FontTests).Assembly.GetManifestResourceStream("StandardFonts/" + fontName + ".afm") ?? throw new InvalidOperationException("The AFM file of " + fontName + " is not embedded");
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    [Fact]
    public void AfmFontMetricsMeasureText()
    {
        #region AfmFontMetrics_Load
        // An AFM file gives the metrics of a PostScript font without its glyphs, here two characters of Helvetica.
        var metrics = AfmFontMetrics.Parse("""
            StartFontMetrics 4.1
            FontName Helvetica
            StartCharMetrics 2
            C 65 ; WX 667 ; N A ; B 14 0 654 718 ;
            C 86 ; WX 667 ; N V ; B 20 0 647 718 ;
            EndCharMetrics
            StartKernData
            StartKernPairs 1
            KPX A V -70
            EndKernPairs
            EndKernData
            EndFontMetrics
            """);

        // The metrics are in 1/1000 of the point size: the width of "AV" at 12 points, with its kerning.
        var units = metrics.GetWidth("A")!.Value.X + metrics.GetKerning("A", "V").X + metrics.GetWidth("V")!.Value.X;
        var width = units * 12 / 1000;
        Assert.Equal(15.168, width);
        #endregion
    }

    [Fact]
    public void AType1FontIsReadFromAPfaOrAPfbFile()
    {
        // The outlines of the sample font are the ones FreeType draws for it (MuPDF, the font embedded in a PDF file):
        // the flex is its two curves, hint replacement and the hints draw nothing, div gives 7/3 rounded to 1/65536,
        // and the accent of a seac glyph is moved by adx - asb + the side bearing of the glyph (Aacute and Aring).
        string[] outlines =
        [
            "", "",
            "M20 0L300 -700L580 0L20 0Z",
            "M50 -550L150 -700L200 -670L50 -550Z",
            "M20 0L300 -700L580 0L20 0ZM170 -670L270 -820L320 -790L170 -670Z",
            "M20 0L300 -700L580 0L20 0ZM155 -670L255 -820L305 -790L155 -670Z",
            "M350 0C520 0 660 -160 660 -350C660 -540 520 -700 350 -700C180 -700 40 -540 40 -350C40 -160 180 0 350 0Z",
            "M30 0L30 -700L130 -700L130 -400L570 -400L570 -700L670 -700L670 0L570 0L570 -300L130 -300L130 0L30 0Z",
            "M10 0L110 0L110 -500L10 -500L10 0Z",
            "M20 0C120 0 220 -10 320 -10C420 -10 520 0 620 0L620 -300L20 -300L20 0Z",
            "M100 -10L150 -10L150 -60L100 -60L100 -10Z",
            "M20 0L520.5 0L520.5 -2.3333282470703125L20 0Z",
            "",
            "M0 0L300 -600L600 0L0 0Z",
        ];
        int[] advances = [250, 250, 600, 333, 600, 610, 700, 700, 500, 600, 250, 540, 400, 600];

        // A PFA file with a custom encoding and encrypted charstrings, and a PFB file with the standard encoding and
        // charstrings that are not encrypted (lenIV -1)
        var standard = FontType1Writer.Sample(standardEncoding: true);
        standard.LenIV = -1;
        var environment = new PooledFontEnvironment(FontResourceLimits.Default, 64 * 1024 * 1024);
        foreach (var (data, hasStandardEncoding) in new[] { (FontType1Writer.Sample().WritePfa(), false), (standard.WritePfb(), true) })
        {
            var face = Assert.Single(FontLoader.Load(data, environment));
            Assert.Equal(("Meziantou Type1", "Regular", "MeziantouType1-Regular"), (face.FamilyName, face.SubfamilyName, face.PostScriptName));
            Assert.Equal((FontOutlineKind.Cff, 1000, 14), (face.Outlines, face.UnitsPerEm, face.GlyphCount));
            Assert.Equal((400, false, false), (face.Weight, face.IsItalic, face.IsMonospaced));

            // The bounding box of the font gives the ascender and the descender, and a line is 1.2 em; the cap height and
            // the x-height are the tops of H and x; the underline is centered on the position of the font
            Assert.Equal((900, -250, 50), (face.HorizontalAscender, face.HorizontalDescender, face.HorizontalLineGap));
            Assert.Equal((-50, -250, 1000, 900), (face.XMin, face.YMin, face.XMax, face.YMax));
            Assert.Equal((700, 500), (face.CapHeight, face.XHeight));
            Assert.Equal((-75, 50), (face.UnderlinePosition, face.UnderlineThickness));

            using var scratch = new GlyphScratch(environment.CreateAllocator("type1"));
            for (var glyph = 0; glyph < face.GlyphCount; glyph++)
            {
                var budget = new GlyphBudget(face.Data.Limits);
                var sink = new SvgPathSink();
                face.DecodeOutline(glyph, sink, scratch, ref budget);
                Assert.Equal(outlines[glyph], sink.ToString());
                Assert.Equal(advances[glyph], face.GetAdvanceWidth(glyph));
            }

            // The character map comes from the glyph names: a variant (a.sc) has no character
            Assert.Equal([1, 2, 4, 5, 6, 11, 13, 0], " AÁÅOﬁ∆a".Select(c => face.MapCodePoint(c)));

            // The CFF table has the names of the glyphs and the encoding of the font
            Assert.True(face.TryGetTable(FontTags.Cff, out var table));
            var cff = CffFont.Load(table.Span);
            Assert.Equal(("Aacute", 2, 4), (cff.GetGlyphName(4), cff.GetGlyphByCode('A'), cff.GetGlyphByName("Aacute")));
            Assert.Equal(hasStandardEncoding ? 0 : 4, cff.GetGlyphByCode(193));

            // The font is subset like a font with CFF outlines, for a PDF file
            Assert.Equal(14, CffFont.Load(FontSubsetter.SubsetCff(face, [2, 4], "Subset")).GlyphCount);
        }

        // Imaging draws the font like any other
        var font = Font.Load(FontType1Writer.Sample().WritePfb());
        Assert.Equal(("Meziantou Type1", 1000), (font.FamilyName, font.UnitsPerEm));
    }

    [Fact]
    public void AType1FontTakesTheMetricsOfItsAfmFile()
    {
        var metrics = AfmFontMetrics.Parse("""
            StartFontMetrics 4.1
            FontName MeziantouType1-Regular
            Ascender 750
            Descender -240
            CapHeight 710
            XHeight 510
            StartCharMetrics 2
            C 65 ; WX 600 ; N A ; B 20 0 580 700 ;
            C 79 ; WX 700 ; N O ; B 40 0 660 700 ;
            EndCharMetrics
            StartKernData
            StartKernPairs 3
            KPX A O -50
            KPX O A -40.4
            KPX A missing -10
            EndKernPairs
            EndKernData
            EndFontMetrics
            """);
        var environment = new PooledFontEnvironment(FontResourceLimits.Default, 64 * 1024 * 1024);
        var face = FontLoader.LoadType1(FontType1Writer.Sample().WritePfa(), metrics, environment);

        Assert.Equal((750, -240, 210), (face.HorizontalAscender, face.HorizontalDescender, face.HorizontalLineGap));
        Assert.Equal((710, 510), (face.CapHeight, face.XHeight));

        // The kerning pairs, rounded to whole units; a pair of a glyph the font does not have is ignored
        Assert.Equal((-50, -40, 0), (face.GetLegacyKerning(2, 6), face.GetLegacyKerning(6, 2), face.GetLegacyKerning(2, 2)));
        var buffer = new GlyphBuffer(face.Data.Limits);
        TextShaper.AddText(buffer, "AO");
        TextShaper.Shape(buffer, face, UnicodeScript.Latin, languages: [], isRightToLeft: false, []);
        Assert.Equal(1250, buffer.Positions[0].XAdvance + buffer.Positions[1].XAdvance);

        // Without metrics, the font has no kerning
        Assert.Equal(0, FontLoader.LoadType1(FontType1Writer.Sample().WritePfb(), metrics: null, environment).GetLegacyKerning(2, 6));
    }

    [Fact]
    public void TheEncodingOfAType1FontIsTheEncodingOfItsCffTable()
    {
        var environment = new PooledFontEnvironment(FontResourceLimits.Default, 64 * 1024 * 1024);
        static CffFont GetCff(FontFace face) => face.TryGetTable(FontTags.Cff, out var table) ? CffFont.Load(table.Span) : throw new InvalidOperationException("No CFF table");

        // A copy of the standard encoding that assigns another name to a code is a custom encoding
        var pfa = Encoding.Latin1.GetString(FontType1Writer.Sample(standardEncoding: true).WritePfa());
        pfa = pfa.Replace("/Encoding StandardEncoding def\n", "/Encoding StandardEncoding 256 array copy\ndup 65 /Aacute put\nreadonly def\n", StringComparison.Ordinal);
        var cff = GetCff(FontLoader.Load(Encoding.Latin1.GetBytes(pfa), environment)[0]);
        Assert.Equal((4, 6, 0), (cff.GetGlyphByCode('A'), cff.GetGlyphByCode('O'), cff.GetGlyphByCode('a')));

        // A literal array gives the names of the codes in order, and later puts override them
        var literal = "/Encoding [/.notdef /A /O /Aacute] dup 3 /H put readonly def\n";
        pfa = Encoding.Latin1.GetString(FontType1Writer.Sample(standardEncoding: true).WritePfa());
        pfa = pfa.Replace("/Encoding StandardEncoding def\n", literal, StringComparison.Ordinal);
        cff = GetCff(FontLoader.Load(Encoding.Latin1.GetBytes(pfa), environment)[0]);
        Assert.Equal((0, 2, 6, 7, 0), (cff.GetGlyphByCode(0), cff.GetGlyphByCode(1), cff.GetGlyphByCode(2), cff.GetGlyphByCode(3), cff.GetGlyphByCode('A')));

        // Every code assigned: 255 supplements, and the first glyphs take a code in the format 0 part
        string[] names = ["space", "A", "acute", "Aacute", "Aring", "O", "H", "x", "E", "period", "fi", "a.sc", "uni2206"];
        var all = FontType1Writer.Sample();
        all.Encoding = new();
        for (var code = 0; code < 256; code++)
        {
            all.Encoding[code] = names[code % names.Length];
        }

        cff = GetCff(FontLoader.Load(all.WritePfb(), environment)[0]);
        for (var code = 0; code < 256; code++)
        {
            Assert.Equal(names[code % names.Length], cff.GetGlyphName(cff.GetGlyphByCode(code)));
        }

        // Every code assigned to a glyph of its own, the glyphs 1 to 256: one code in the format 0 part
        var distinct = FontType1Writer.Sample();
        distinct.Encoding = new();
        for (var code = 0; code < 256; code++)
        {
            var name = string.Create(CultureInfo.InvariantCulture, $"g{code}");
            distinct.CharStrings.Insert(1 + code, (name, FontType1Writer.Charstring(0, 250, "hsbw", "endchar")));
            distinct.Encoding[code] = name;
        }

        cff = GetCff(FontLoader.Load(distinct.WritePfa(), environment)[0]);
        for (var code = 0; code < 256; code++)
        {
            Assert.Equal((code + 1, string.Create(CultureInfo.InvariantCulture, $"g{code}")), (cff.GetGlyphByCode(code), cff.GetGlyphName(code + 1)));
        }
    }

    [Fact]
    public void AType1FontMatrixGivesTheUnitsPerEm()
    {
        // A matrix of 1/2048 is an em of 2048 units; a slanted matrix transforms the outlines
        var environment = new PooledFontEnvironment(FontResourceLimits.Default, 64 * 1024 * 1024);
        var large = FontType1Writer.Sample();
        large.FontMatrix = "[0.00048828125 0 0 0.00048828125 0 0]";
        var face = FontLoader.LoadType1(large.WritePfb(), metrics: null, environment);
        Assert.Equal((2048, 600), (face.UnitsPerEm, face.GetAdvanceWidth(2)));
        Assert.True(face.TryGetTable(FontTags.Cff, out var table));
        Assert.Equal([1.0 / 2048, 0, 0, 1.0 / 2048, 0, 0], CffFont.Load(table.Span).FontMatrix);

        var slanted = FontType1Writer.Sample();
        slanted.FontMatrix = "[0.001 0 0.0002 0.001 0 0]";
        slanted.ItalicAngle = -11.3;
        slanted.Weight = "Bold";
        face = FontLoader.LoadType1(slanted.WritePfb(), metrics: null, environment);
        using var scratch = new GlyphScratch(environment.CreateAllocator("type1"));
        var budget = new GlyphBudget(face.Data.Limits);
        var sink = new SvgPathSink();
        face.DecodeOutline(2, sink, scratch, ref budget);
        Assert.Equal("M20 0L440 -700L580 0L20 0Z", sink.ToString());
        Assert.Equal((1000, 700, true, "Bold Italic"), (face.UnitsPerEm, face.Weight, face.IsItalic, face.SubfamilyName));

        // A weight other than regular and bold is a typographic subfamily
        var light = FontType1Writer.Sample();
        light.Weight = "Light";
        face = FontLoader.LoadType1(light.WritePfa(), metrics: null, environment);
        Assert.Equal((300, "Meziantou Type1", "Light"), (face.Weight, face.FamilyName, face.SubfamilyName));
    }

    [Fact]
    public void AMalformedType1FontFailsWithAnInvalidFontException()
    {
        var environment = new PooledFontEnvironment(FontResourceLimits.Default, 64 * 1024 * 1024);
        FontFace Load(FontType1Writer writer) => FontLoader.LoadType1(writer.WritePfb(), metrics: null, environment);
        FontType1Writer WithGlyph(params object[] tokens)
        {
            var writer = FontType1Writer.Sample();
            writer.CharStrings[2] = ("A", FontType1Writer.Charstring(tokens));
            return writer;
        }

        Assert.Throws<UnknownFontFormatException>(() => FontLoader.LoadType1("%!PS-Adobe-3.0"u8, metrics: null, environment));

        // The segments of the PFB file, and the encrypted part
        var pfb = FontType1Writer.Sample().WritePfb();
        Assert.Throws<InvalidFontException>(() => FontLoader.Load(pfb.AsSpan(0, 100), environment));
        Assert.Throws<InvalidFontException>(() => FontLoader.Load(pfb.AsSpan(0, pfb.Length - 700), environment));
        var pfa = Encoding.Latin1.GetString(FontType1Writer.Sample().WritePfa());
        Assert.Throws<InvalidFontException>(() => FontLoader.Load(Encoding.Latin1.GetBytes(pfa.Replace("currentfile eexec", "currentfile", StringComparison.Ordinal)), environment));
        Assert.Throws<InvalidFontException>(() => FontLoader.Load(Encoding.Latin1.GetBytes(pfa.Replace("/FontType 1 def", "", StringComparison.Ordinal)), environment));

        // A font without any charstring that can be converted: the message names the first glyph
        var broken = FontType1Writer.Sample();
        for (var i = 0; i < broken.CharStrings.Count; i++)
        {
            broken.CharStrings[i] = (broken.CharStrings[i].Name, FontType1Writer.Charstring("pop"));
        }

        var exception = Assert.Throws<InvalidFontException>(() => Load(broken));
        Assert.Contains("glyph '.notdef'", exception.Message, StringComparison.Ordinal);

        // A line longer than a number of a CFF charstring can describe is not malformed: it is written as two lines
        var far = Load(WithGlyph(20, 600, "hsbw", 40000, 0, "rlineto", -40000, 0, "rlineto", "endchar"));
        using var scratch = new GlyphScratch(environment.CreateAllocator("type1"));
        var budget = new GlyphBudget(far.Data.Limits);
        var sink = new SvgPathSink();
        far.DecodeOutline(2, sink, scratch, ref budget);
        Assert.Equal("M20 0L20020 0L40020 0L20020 0L20 0Z", sink.ToString());
    }

    [Fact]
    public void AMalformedCharstringOfAType1FontIsAnEmptyGlyph()
    {
        var environment = new PooledFontEnvironment(FontResourceLimits.Default, 64 * 1024 * 1024);
        var valid = GetOutlines(FontType1Writer.Sample());

        // The glyph 2 keeps its width, and the other glyphs their outlines; Aacute and Aring, 4 and 5, are made of it
        object[][] charstrings =
        [
            [20, 600, "hsbw", 100, 0, "rlineto", 0, 100, "rlineto", 5, "rlineto", "endchar"],
            [20, 600, "hsbw", 99, "callsubr", "endchar"],
            [20, 600, "hsbw", 1, 0, "div", "endchar"],
            [20, 600, "hsbw", "pop", "endchar"],
            [20, 600, "hsbw", 50, 150, 120, 65, 1, "seac"],
            [20, 600, "hsbw", 0, 1, "callothersubr", 0, 0, "rlineto", "endchar"],
            [20, 600, "hsbw", .. Enumerable.Repeat<object>(1, 49), "hstem", "endchar"],
        ];
        foreach (var charstring in charstrings)
        {
            var writer = FontType1Writer.Sample();
            writer.CharStrings[2] = ("A", FontType1Writer.Charstring(charstring));
            var outlines = GetOutlines(writer);
            Assert.Equal(("", 600), outlines[2]);
            Assert.Equal(("", 600), outlines[4]);
            Assert.Equal(("", 610), outlines[5]);
            for (var glyph = 0; glyph < valid.Count; glyph++)
            {
                if (glyph is not (2 or 4 or 5))
                {
                    Assert.Equal(valid[glyph], outlines[glyph]);
                }
            }
        }

        // The charstring ends before it gives a width
        var withoutWidth = FontType1Writer.Sample();
        withoutWidth.CharStrings[2] = ("A", FontType1Writer.Charstring(20, "hsbw", "endchar"));
        Assert.Equal(("", 0), GetOutlines(withoutWidth)[2]);

        // A subroutine that calls itself, which only the glyph 8 uses
        var recursive = FontType1Writer.Sample();
        recursive.Subroutines[5] = FontType1Writer.Charstring(5, "callsubr", "return");
        Assert.Equal([.. valid.Take(8), ("", 500), .. valid.Skip(9)], GetOutlines(recursive));

        List<(string Outline, int Advance)> GetOutlines(FontType1Writer writer) => GetType1Outlines(FontLoader.LoadType1(writer.WritePfb(), metrics: null, environment));
    }

    private static List<(string Outline, int Advance)> GetType1Outlines(FontFace face)
    {
        using var scratch = new GlyphScratch(face.Data.Environment.CreateAllocator("type1"));
        var result = new List<(string, int)>();
        for (var glyph = 0; glyph < face.GlyphCount; glyph++)
        {
            var budget = new GlyphBudget(face.Data.Limits);
            var sink = new SvgPathSink();
            face.DecodeOutline(glyph, sink, scratch, ref budget);
            result.Add((sink.ToString(), face.GetAdvanceWidth(glyph)));
        }

        return result;
    }

    [Fact]
    public void WhatOtherReadersAcceptInACharstringOfAType1FontIsAccepted()
    {
        // FreeType draws the same outline for each of them: the operator 15 of old fonts and the operators that do not
        // exist clear the stack, a subroutine that is not defined draws nothing, and the stack holds 48 numbers
        var environment = new PooledFontEnvironment(FontResourceLimits.Default, 64 * 1024 * 1024);
        object[][] codes =
        [
            [],
            [1, 2, new byte[] { 15 }],
            [new byte[] { 15 }],
            [5, 6, new byte[] { 2 }],
            [5, 6, new byte[] { 12, 99 }],
            [3, "callsubr"],
            [4, 1, 3, "callothersubr", "pop", "callsubr"],
            [7, "callsubr"],
            [.. Enumerable.Repeat<object>(1, 48), "hstem"],
        ];
        foreach (var code in codes)
        {
            var writer = FontType1Writer.Sample();
            writer.Subroutines[3] = null;
            writer.Subroutines.Add(null);
            writer.CharStrings[2] = ("A", FontType1Writer.Charstring([20, 600, "hsbw", .. code, 280, 700, "rlineto", 280, -700, "rlineto", "closepath", "endchar"]));
            Assert.Equal(("M20 0L300 -700L580 0L20 0Z", 600), GetType1Outlines(FontLoader.LoadType1(writer.WritePfb(), metrics: null, environment))[2]);
        }
    }

    [Fact]
    public void TheFirstSubroutinesOfAHybridType1FontAreUsed()
    {
        // The second array has the subroutines of the high resolutions; their numbers are the same, not their outlines
        var environment = new PooledFontEnvironment(FontResourceLimits.Default, 64 * 1024 * 1024);
        var expected = GetType1Outlines(FontLoader.LoadType1(FontType1Writer.Sample().WritePfb(), metrics: null, environment));
        var hybrid = FontType1Writer.Sample();
        hybrid.HighResolutionSubroutines = [.. hybrid.Subroutines, FontType1Writer.Charstring("return")];
        hybrid.HighResolutionSubroutines[5] = FontType1Writer.Charstring(33, 0, "rlineto", "return");
        Assert.Equal(expected, GetType1Outlines(FontLoader.LoadType1(hybrid.WritePfb(), metrics: null, environment)));

        // An empty array is not the one of the font
        hybrid.HighResolutionSubroutines = [.. hybrid.Subroutines];
        hybrid.Subroutines.Clear();
        Assert.Equal(expected, GetType1Outlines(FontLoader.LoadType1(hybrid.WritePfb(), metrics: null, environment)));
    }

    [Fact]
    public void TheEncryptedPartOfAType1FontCanStartWithANull()
    {
        // The first encrypted byte is not a space, a tab, a carriage return or a line feed (7.2). The other white space
        // characters of PostScript are bytes of the encrypted part.
        var environment = new PooledFontEnvironment(FontResourceLimits.Default, 64 * 1024 * 1024);
        var expected = GetType1Outlines(FontLoader.LoadType1(FontType1Writer.Sample().WritePfb(), metrics: null, environment));
        foreach (var firstByte in (byte[])[0xB4, 0x00, 0x0C])
        {
            Assert.Equal(expected, GetType1Outlines(FontLoader.LoadType1(FontType1Writer.Sample().WriteBinaryPfa(firstByte), metrics: null, environment)));
        }
    }

    [Fact]
    public void TheSubroutinesOfAType1FontAreHashedWithARandomSeed()
    {
        // A font can choose thousands of indexes that have the same remainder: with their own values as hash codes, they
        // would all be in one bucket of the dictionary
        var environment = new PooledFontEnvironment(FontResourceLimits.Default, 64 * 1024 * 1024);
        using var font = Type1Font.Read(FontType1Writer.Sample().WritePfb(), environment.CreateAllocator("type1"));
        Assert.Same(RandomizedEqualityComparer<int>.Instance, font.Subroutines.Comparer);
    }

    [Fact]
    public void AType1FontIsBoundedByTheLimits()
    {
        // Subroutines that call the next one twice, ten deep: a charstring of a few bytes runs about 5,000 operators
        var writer = FontType1Writer.Sample();
        writer.Subroutines.Clear();
        for (var i = 0; i < 9; i++)
        {
            writer.Subroutines.Add(FontType1Writer.Charstring(i + 1, "callsubr", i + 1, "callsubr", "return"));
        }

        writer.Subroutines.Add(FontType1Writer.Charstring(1, 0, "rlineto", "return"));
        writer.CharStrings.Clear();
        writer.CharStrings.Add(("A", FontType1Writer.Charstring(0, 500, "hsbw", 0, 0, "rmoveto", 0, "callsubr", "closepath", "endchar")));
        var data = writer.WritePfb();

        var face = FontLoader.LoadType1(data, metrics: null, new PooledFontEnvironment(FontResourceLimits.Default, 1024 * 1024));
        Assert.Equal((2, 500), (face.GlyphCount, face.GetAdvanceWidth(1)));
        var exception = Assert.Throws<FontResourceLimitException>(() => FontLoader.LoadType1(data, metrics: null, new PooledFontEnvironment(new FontResourceLimits { MaxGlyphComplexity = 1000 }, 1024 * 1024)));
        Assert.Equal(FontResourceLimitKind.GlyphComplexity, exception.Kind);

        // The largest complexity removes the limit: the budget of the font does not wrap around
        face = FontLoader.LoadType1(data, metrics: null, new PooledFontEnvironment(new FontResourceLimits { MaxGlyphComplexity = long.MaxValue }, 1024 * 1024));
        Assert.Equal(2, face.GlyphCount);
        Assert.Equal(FontResourceLimitKind.EncodedBytes, Assert.Throws<FontResourceLimitException>(() => FontLoader.LoadType1(data, metrics: null, new PooledFontEnvironment(new FontResourceLimits { MaxEncodedBytes = 100 }, 1024 * 1024))).Kind);
        Assert.Equal(FontResourceLimitKind.FontBytes, Assert.Throws<FontResourceLimitException>(() => FontLoader.Load(data, new PooledFontEnvironment(new FontResourceLimits { MaxFontBytes = data.Length }, 1024 * 1024))).Kind);

        // The decrypted font program and the converted charstrings are rented from the environment
        Assert.Equal(FontResourceLimitKind.LiveAllocationBytes, Assert.Throws<FontResourceLimitException>(() => FontLoader.Load(data, new PooledFontEnvironment(FontResourceLimits.Default, maxLiveAllocationBytes: 1024))).Kind);
    }

    [Fact]
    public void UnsupportedType1FontsFailWithAnUnsupportedFontFeatureException()
    {
        var environment = new PooledFontEnvironment(FontResourceLimits.Default, 64 * 1024 * 1024);
        foreach (var extra in new[] { "/FontType 3 def\n", "/BlendDesignPositions [[0] [1]] def\n", "/PaintType 2 def\n", "/CIDFontType 0 def\n" })
        {
            var writer = FontType1Writer.Sample();
            writer.ExtraClearText = extra;
            Assert.Throws<UnsupportedFontFeatureException>(() => FontLoader.LoadType1(writer.WritePfa(), metrics: null, environment));
        }

        var blend = FontType1Writer.Sample();
        blend.CharStrings[2] = ("A", FontType1Writer.Charstring(20, 600, "hsbw", 1, 2, 2, 14, "callothersubr", "endchar"));
        Assert.Throws<UnsupportedFontFeatureException>(() => FontLoader.LoadType1(blend.WritePfa(), metrics: null, environment));
    }

    [Fact]
    public void Documentation_LoadType1Font()
    {
        var pfbFile = FontType1Writer.Sample().WritePfb();
        var afmFile = "StartFontMetrics 4.1\nStartKernData\nStartKernPairs 1\nKPX A O -50\nEndKernPairs\nEndKernData\nEndFontMetrics\n";

        #region Fonts_LoadType1
        var environment = new PooledFontEnvironment(FontResourceLimits.Default, maxLiveAllocationBytes: 64 * 1024 * 1024);

        // A PFB or PFA file is detected from its content, like the other formats: it becomes a face with CFF outlines
        var face = FontLoader.Load(pfbFile, environment)[0];
        Assert.Equal(FontOutlineKind.Cff, face.Outlines);

        // The characters come from the names of the glyphs: "A" is the character A
        var glyph = face.MapCodePoint('A');
        Assert.Equal(600, face.GetAdvanceWidth(glyph));

        // The AFM file of the font adds its kerning
        var metrics = AfmFontMetrics.Parse(afmFile);
        var kerned = FontLoader.LoadType1(pfbFile, metrics, environment);
        Assert.Equal(-50, kerned.GetLegacyKerning(glyph, kerned.MapCodePoint('O')));
        #endregion
    }

    [Fact]
    public void ImagingDrawsAType1FontWithTheKerningOfItsAfmFile()
    {
        var pfbFile = FontType1Writer.Sample().WritePfb();
        var afmFile = "StartFontMetrics 4.1\nStartKernData\nStartKernPairs 1\nKPX A O -50\nEndKernPairs\nEndKernData\nEndFontMetrics\n";

        // Font.Load reads a PFB or a PFA file like any other font file. LoadType1 adds the kerning of its AFM file.
        var metrics = AfmFontMetrics.Parse(afmFile);
        var font = Font.LoadType1(pfbFile, metrics);
        var layout = TextLayout.Create("AO", new TextStyle(font, 100));

        // A is 600 units wide and O 700, less 50 for the kerning pair, at 100 pixels per 1000 units
        Assert.Equal(125, layout.Width);

        Assert.Equal(130, TextLayout.Create("AO", new TextStyle(Font.Load(pfbFile), 100)).Width);
        Assert.Equal(130, TextLayout.Create("AO", new TextStyle(Font.LoadType1(pfbFile, metrics: null), 100)).Width);

        // The PFA and the PFB files of a font draw the same pixels; the accented character (seac) draws its base and its
        // accent, the flex its two curves
        var pfa = Font.Load(FontType1Writer.Sample().WritePfa());
        Assert.Equal(("Meziantou Type1", FontOutlineKind.Cff), (pfa.FamilyName, pfa.Face.Outlines));
        Assert.Equal(Render(Font.Load(pfbFile)), Render(pfa));
        var accented = Render(pfa, "\u00C1");
        var plain = Render(pfa, "A");
        Assert.NotEqual(plain, accented);
        Assert.True(accented.Sum() > plain.Sum());

        // The file of a font, and its errors
        var directory = TestFiles.CreateDirectory();
        try
        {
            var path = directory / "font.pfb";
            File.WriteAllBytes(path, pfbFile);
            Assert.Equal(125, TextLayout.Create("AO", new TextStyle(Font.LoadType1(path, metrics), 100)).Width);
            Assert.Throws<ArgumentException>(() => Font.LoadType1("", metrics));
            var limited = new FontLoadOptions { Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxEncodedBytes = pfbFile.Length - 1 } } };
            Assert.Equal(ImageResourceLimitKind.EncodedBytes, Assert.Throws<ImageResourceLimitException>(() => Font.LoadType1(path, metrics, limited)).Kind);
            Assert.Equal(ImageResourceLimitKind.EncodedBytes, Assert.Throws<ImageResourceLimitException>(() => Font.LoadType1(pfbFile, metrics, limited)).Kind);

            // The bytes of the file are charged to the live allocations while the font is converted
            var small = new FontLoadOptions { Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxLiveAllocationBytes = pfbFile.Length - 1 } } };
            Assert.Equal(ImageResourceLimitKind.LiveAllocationBytes, Assert.Throws<ImageResourceLimitException>(() => Font.LoadType1(path, metrics, small)).Kind);
            Assert.Throws<FileNotFoundException>(() => Font.LoadType1(directory / "missing.pfb", metrics));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }

        Assert.Throws<UnknownImageFormatException>(() => Font.LoadType1(FontSamples.Boxes().Build(), metrics));
        Assert.Throws<InvalidImageContentException>(() => Font.LoadType1(pfbFile.AsSpan(0, pfbFile.Length - 700), metrics));
        Assert.Throws<InvalidImageContentException>(() => Font.Load(pfbFile.AsSpan(0, 100)));

        static int[] Render(Font font, string text = "A\u00C1O\u00C5xE.\uFB01")
        {
            var layout = TextLayout.Create(text, new TextStyle(font, 24));
            using var image = new Image<Gray8>((int)Math.Ceiling(layout.Width) + 4, (int)Math.Ceiling(layout.Height) + 4, new Gray8(0));
            image.Draw(canvas => canvas.FillText(new Drawing.SolidBrush(new Rgba32(255, 255, 255)), layout, new PointD(2, 2)), TestContext.Current.CancellationToken);
            return DrawingTestSupport.ReadSamples(image.Frames[0]);
        }
    }

    [Fact]
    public void Documentation_LoadFontFace()
    {
        #region Fonts_LoadFontFace
        static string DescribeFont(string path)
        {
            // The limits that protect the application from hostile fonts, and the storage of the temporary buffers
            var environment = new PooledFontEnvironment(FontResourceLimits.Default, maxLiveAllocationBytes: 64 * 1024 * 1024);

            // One face per font of the file: a font collection has several
            using var stream = File.OpenRead(path);
            var face = FontLoader.Load(stream, environment)[0];

            var glyph = face.MapCodePoint('A'); // 0 when the font does not have the character
            return string.Create(
                CultureInfo.InvariantCulture,
                $"{face.FamilyName} {face.SubfamilyName}: {face.UnitsPerEm} units per em, 'A' is glyph {glyph}, {face.GetAdvanceWidth(glyph)} units wide");
        }
        #endregion

        var path = FixtureRoot.GetDirectory() / "fonts" / "noto-sans" / "NotoSans-Regular.subset.ttf";
        Assert.Equal("Noto Sans Regular: 1000 units per em, 'A' is glyph 34, 639 units wide", DescribeFont(path));
    }

    [Fact]
    public void Documentation_LoadErrors()
    {
        #region Fonts_LoadErrors
        var environment = new PooledFontEnvironment(FontResourceLimits.Default, maxLiveAllocationBytes: 64 * 1024 * 1024);

        // The format is detected from the content: this is not a font
        Assert.Throws<UnknownFontFormatException>(() => FontLoader.Load("<!DOCTYPE html>"u8, environment));

        // A limit is exceeded: the file is larger than what the application accepts
        var limits = new FontResourceLimits { MaxEncodedBytes = 1024 };
        var exception = Assert.Throws<FontResourceLimitException>(() => FontLoader.Load(new byte[4096], new PooledFontEnvironment(limits, 1024 * 1024)));
        Assert.Equal(FontResourceLimitKind.EncodedBytes, exception.Kind);
        #endregion
    }

    [Fact]
    public void Documentation_WoffMetadata()
    {
        #region Fonts_WoffMetadata
        static (string? Metadata, ReadOnlyMemory<byte> PrivateData) ReadWoffBlocks(byte[] woff)
        {
            var environment = new PooledFontEnvironment(FontResourceLimits.Default, maxLiveAllocationBytes: 64 * 1024 * 1024);
            var face = FontLoader.Load(woff, environment)[0];

            // The XML document of the metadata block, or null when the file has none
            var metadata = face.Data.GetWoffMetadata();

            // The private data block, empty when the file has none
            var privateData = face.Data.GetWoffPrivateData();
            return (metadata, privateData);
        }
        #endregion

        var (metadata, privateData) = ReadWoffBlocks(FontBuilder.WriteWoff(FontSamples.Boxes().Build(), metadata: "<metadata version=\"1.0\"><vendor name=\"Meziantou\"/></metadata>"u8.ToArray(), privateData: [42]));
        Assert.Equal("<metadata version=\"1.0\"><vendor name=\"Meziantou\"/></metadata>", metadata);
        Assert.Equal((byte)42, privateData.Span[0]);
    }

    [Fact]
    public void Documentation_DecodeOutline()
    {
        var path = FixtureRoot.GetDirectory() / "fonts" / "noto-sans" / "NotoSans-Regular.subset.ttf";
        var face = FontLoader.Load(File.ReadAllBytes(path), new PooledFontEnvironment(FontResourceLimits.Default, 64 * 1024 * 1024))[0];

        #region Fonts_DecodeOutline
        static (string Path, GlyphBox Bounds) GetOutline(FontFace face, char character)
        {
            var glyph = face.MapCodePoint(character);

            // The working storage of the outline, rented from the environment of the font, and the budget of the glyph
            using var scratch = new GlyphScratch(face.Data.Environment.CreateAllocator("outline"));
            var budget = new GlyphBudget(face.Data.Limits);

            var sink = new SvgPathSink();
            face.DecodeOutline(glyph, sink, scratch, ref budget);

            face.TryGetGlyphBounds(glyph, scratch, out var bounds); // false for a glyph without outline, such as a space
            return (sink.ToString(), bounds);
        }
        #endregion

        var (svgPath, glyphBounds) = GetOutline(face, 'l');
        Assert.Equal("M173 0L85 0L85 -760L173 -760L173 0Z", svgPath);
        Assert.Equal(new GlyphBox(85, 0, 173, 760), glyphBounds);
    }

    [Fact]
    public void Documentation_SvgDocument()
    {
        var face = FontLoader.Load(FontSamples.SvgBoxes().Build(), new PooledFontEnvironment(FontResourceLimits.Default, 64 * 1024 * 1024))[0];

        #region Fonts_SvgDocument
        static string? GetSvgDocument(FontFace face, char character)
        {
            var glyph = face.MapCodePoint(character);
            if (!face.TryGetSvgGlyph(glyph, out var svgGlyph))
                return null; // no SVG description: the glyph is drawn from its outline, or from another color table

            // The text of the document, expanded when the font compresses it. The document can describe several glyphs
            // (FirstGlyphId to LastGlyphId): the element of this one has the identifier "glyph" + GlyphId.
            return Encoding.UTF8.GetString(face.GetSvgDocument(svgGlyph).Span);
        }
        #endregion

        Assert.Contains("id=\"glyph2\"", GetSvgDocument(face, 'A'), StringComparison.Ordinal);
        Assert.StartsWith("<svg xmlns=\"http://www.w3.org/2000/svg\" id=\"glyph4\"", GetSvgDocument(face, 'C'), StringComparison.Ordinal);
        Assert.Null(GetSvgDocument(face, ' '));
    }

    [Fact]
    public void AFontGivesTheSvgDocumentOfAGlyph()
    {
        var face = FontLoader.Load(FontSamples.SvgBoxes().Build(), new PooledFontEnvironment(FontResourceLimits.Default, 64 * 1024 * 1024))[0];
        Assert.True(face.HasSvgGlyphs);
        Assert.True(face.HasColorGlyphs);

        // A and B share a record, and E has a record of its own that refers to the same document.
        Assert.True(face.TryGetSvgGlyph(FontSamples.SvgA, out var a));
        Assert.True(face.TryGetSvgGlyph(FontSamples.SvgB, out var b));
        Assert.True(face.TryGetSvgGlyph(FontSamples.SvgE, out var e));
        Assert.Equal((FontSamples.SvgA, FontSamples.SvgA, FontSamples.SvgB, false), (a.GlyphId, a.FirstGlyphId, a.LastGlyphId, a.IsCompressed));
        Assert.Equal((FontSamples.SvgB, a.Offset, a.Length), (b.GlyphId, b.Offset, b.Length));
        Assert.Equal((FontSamples.SvgE, FontSamples.SvgE, FontSamples.SvgE, a.Offset, a.Length), (e.GlyphId, e.FirstGlyphId, e.LastGlyphId, e.Offset, e.Length));

        // The document of a glyph that is not compressed is the bytes of the font.
        Assert.Equal(face.Data.Bytes.Slice(a.Offset, a.Length).ToArray(), face.GetSvgDocument(a).ToArray());

        // A compressed document is expanded.
        Assert.True(face.TryGetSvgGlyph(FontSamples.SvgC, out var c));
        Assert.True(c.IsCompressed);
        Assert.Equal([0x1F, 0x8B, 0x08], face.Data.Bytes.Slice(c.Offset, 3).ToArray());
        Assert.EndsWith("</svg>", Encoding.UTF8.GetString(face.GetSvgDocument(c).Span), StringComparison.Ordinal);

        // The glyphs without a record, and those that are not glyphs of the font.
        Assert.False(face.TryGetSvgGlyph(0, out _));
        Assert.False(face.TryGetSvgGlyph(1, out _));
        Assert.False(face.TryGetSvgGlyph(face.GlyphCount, out _));
        Assert.False(face.TryGetSvgGlyph(-1, out _));
        Assert.Throws<ArgumentException>("glyph", () => face.GetSvgDocument(default));

        // A font without the table.
        var boxes = FontLoader.Load(FontSamples.Boxes().Build(), new PooledFontEnvironment(FontResourceLimits.Default, 64 * 1024 * 1024))[0];
        Assert.False(boxes.HasSvgGlyphs);
        Assert.False(boxes.TryGetSvgGlyph(1, out _));
    }

    [Fact]
    public void AMalformedSvgTableIsLeftOut()
    {
        static FontFace Load(byte[] table)
        {
            var font = FontSamples.Boxes();
            font.RawTables["SVG "] = table;
            return FontLoader.Load(font.Build(), new PooledFontEnvironment(FontResourceLimits.Default, 64 * 1024 * 1024))[0];
        }

        var document = Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\"/>");
        Assert.True(Load(FontSamples.WriteSvgTable([(1, 1, document), (2, 3, document)])).HasSvgGlyphs);

        // Records that are not sorted, that overlap, whose range is reversed, or whose document is out of the table.
        Assert.False(Load(FontSamples.WriteSvgTable([(2, 2, document), (1, 1, document)])).HasSvgGlyphs);
        Assert.False(Load(FontSamples.WriteSvgTable([(1, 2, document), (2, 3, document)])).HasSvgGlyphs);
        Assert.False(Load(FontSamples.WriteSvgTable([(2, 1, document)])).HasSvgGlyphs);
        var table = FontSamples.WriteSvgTable([(1, 1, document)]);
        Assert.False(Load(table[..^1]).HasSvgGlyphs);

        // A version that is not known, and a list without record.
        table = FontSamples.WriteSvgTable([(1, 1, document)]);
        table[1] = 1;
        Assert.False(Load(table).HasSvgGlyphs);
        Assert.False(Load(FontSamples.WriteSvgTable([])).HasSvgGlyphs);
    }

    [Fact]
    public void AMalformedCompressedSvgDocumentIsAnErrorOfTheFont()
    {
        static (FontFace Face, SvgGlyph Glyph) Load(byte[] compressed, FontResourceLimits? limits = null)
        {
            var font = FontSamples.Boxes();
            font.RawTables["SVG "] = FontSamples.WriteSvgTable([(1, 1, compressed)]);
            var face = FontLoader.Load(font.Build(), new PooledFontEnvironment(limits ?? FontResourceLimits.Default, 64 * 1024 * 1024))[0];
            Assert.True(face.TryGetSvgGlyph(1, out var glyph));
            Assert.True(glyph.IsCompressed);
            return (face, glyph);
        }

        var text = Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\"><rect id=\"glyph1\" width=\"10\" height=\"10\"/></svg>");
        var compressed = FontSamples.Gzip(text);
        var (face, glyph) = Load(compressed);
        Assert.Equal(text, face.GetSvgDocument(glyph).ToArray());

        // A corrupted checksum, a length that does not match, a truncated stream, data after the stream.
        var corrupted = compressed.ToArray();
        corrupted[^5] ^= 0xFF;
        (face, glyph) = Load(corrupted);
        Assert.Throws<InvalidFontException>(() => face.GetSvgDocument(glyph));

        var longer = compressed.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(longer.AsSpan(longer.Length - 4), (uint)text.Length + 1);
        (face, glyph) = Load(longer);
        Assert.Throws<InvalidFontException>(() => face.GetSvgDocument(glyph));

        var shorter = compressed.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(shorter.AsSpan(shorter.Length - 4), (uint)text.Length - 1);
        (face, glyph) = Load(shorter);
        Assert.Throws<InvalidFontException>(() => face.GetSvgDocument(glyph));

        (face, glyph) = Load(compressed[..10]);
        Assert.Throws<InvalidFontException>(() => face.GetSvgDocument(glyph));

        // A declared length beyond the limit of the font is refused before anything is allocated.
        var huge = compressed.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(huge.AsSpan(huge.Length - 4), 0x7FFFFFFF);
        (face, glyph) = Load(huge, new FontResourceLimits { MaxFontBytes = 1024 * 1024 });
        Assert.Equal(FontResourceLimitKind.FontBytes, Assert.Throws<FontResourceLimitException>(() => face.GetSvgDocument(glyph)).Kind);
    }

    [Fact]
    public void AnSvgDocumentIsBoundedByTheComplexityOfAGlyphBeforeItIsExpanded()
    {
        // The text of a document costs an operation per 16 bytes, compressed or not: with a limit of 1,000 operations, a
        // document of 16,000 bytes is read, at each call (the font keeps no expanded document), and one of 16,001 bytes
        // is refused before it is expanded. Several records can share the document.
        const string Start = "<svg xmlns=\"http://www.w3.org/2000/svg\"><rect id=\"glyph1\" width=\"10\" height=\"10\"/>";
        var text = Encoding.UTF8.GetBytes(Start + new string(' ', 16_000 - Start.Length - 6) + "</svg>");
        var limits = new FontResourceLimits { MaxGlyphComplexity = 1000 };
        foreach (var compress in new[] { false, true })
        {
            var font = FontSamples.Boxes();
            font.RawTables["SVG "] = FontSamples.WriteSvgTable([(1, 1, Encode(text, compress)), (2, 3, Encode(text, compress))]);
            var face = FontLoader.Load(font.Build(), new PooledFontEnvironment(limits, 64 * 1024 * 1024))[0];
            Assert.True(face.TryGetSvgGlyph(1, out var first));
            Assert.True(face.TryGetSvgGlyph(3, out var last));
            Assert.Equal(compress, first.IsCompressed);
            Assert.Equal(text, face.GetSvgDocument(first).ToArray());
            Assert.Equal(text, face.GetSvgDocument(last).ToArray());
            Assert.Equal(text, face.GetSvgDocument(last).ToArray());

            font.RawTables["SVG "] = FontSamples.WriteSvgTable([(1, 1, Encode([.. text, (byte)' '], compress))]);
            face = FontLoader.Load(font.Build(), new PooledFontEnvironment(limits, 64 * 1024 * 1024))[0];
            Assert.True(face.TryGetSvgGlyph(1, out first));
            var exception = Assert.Throws<FontResourceLimitException>(() => face.GetSvgDocument(first));
            Assert.Equal(FontResourceLimitKind.GlyphComplexity, exception.Kind);
            Assert.Equal(1001, exception.Requested);
        }

        static byte[] Encode(byte[] text, bool compress) => compress ? FontSamples.Gzip(text) : text;
    }

    [Fact]
    public void Documentation_VariableFont()
    {
        var path = FixtureRoot.GetDirectory() / "fonts" / "noto-sans-variable" / "NotoSans-Variable.subset.ttf";
        var face = FontLoader.Load(File.ReadAllBytes(path), new PooledFontEnvironment(FontResourceLimits.Default, 64 * 1024 * 1024))[0];

        #region Fonts_VariableFont
        static FontFace WithWeight(FontFace face, int weight)
        {
            // One value per axis, in the order of the axes, as 16.16 fixed-point numbers
            var coordinates = new int[face.Axes.Length];
            for (var i = 0; i < face.Axes.Length; i++)
            {
                coordinates[i] = face.Axes[i].Tag == ShapingFeature.ToTag("wght") ? weight << 16 : face.Axes[i].Default;
            }

            // The face of the instance shares the data of the font
            return face.WithCoordinates(coordinates);
        }
        #endregion

        var glyph = face.MapCodePoint('o');
        Assert.Equal((605, 637), (face.GetAdvanceWidth(glyph), WithWeight(face, 900).GetAdvanceWidth(glyph)));
        Assert.Equal((ShapingFeature.ToTag("wght"), 100 << 16, 400 << 16, 900 << 16), (face.Axes[0].Tag, face.Axes[0].Minimum, face.Axes[0].Default, face.Axes[0].Maximum));
    }

    [Fact]
    public void Documentation_Subset()
    {
        var path = FixtureRoot.GetDirectory() / "fonts" / "noto-sans" / "NotoSans-Regular.subset.ttf";
        var face = FontLoader.Load(File.ReadAllBytes(path), new PooledFontEnvironment(FontResourceLimits.Default, 64 * 1024 * 1024))[0];

        #region Fonts_Subset
        static byte[] Subset(FontFace face, string text)
        {
            // The glyphs the document uses; the closure adds the glyph 0 and the components of composite glyphs
            var glyphs = new HashSet<int>();
            foreach (var rune in text.EnumerateRunes())
            {
                glyphs.Add(face.MapCodePoint(rune.Value));
            }

            // A font program to embed in a document that refers to the glyphs by their identifiers, such as a PDF file:
            // the identifiers are kept, the other glyphs are empty, and there is no character map
            return face.Outlines is FontOutlineKind.TrueType
                ? FontSubsetter.SubsetTrueType(face, glyphs, keepHinting: false)
                : throw new NotSupportedException("SubsetCff gives the CFF table of a font with CFF outlines");
        }
        #endregion

        var subset = Subset(face, "Hello");
        Assert.HasCountLessThan(File.ReadAllBytes(path).Length, subset);
        Assert.Equal([0, face.MapCodePoint('H')], FontSubsetter.GetClosure(face, [face.MapCodePoint('H')]).ToArray());
    }

    [Fact]
    public void Documentation_FontDirectory()
    {
        var directory = FixtureRoot.GetDirectory() / "fonts" / "noto-sans";

        #region Fonts_FontDirectory
        static string? FindFont(string directory, string familyName)
        {
            // The fonts of a directory and of its subdirectories: only the tables that describe a face are read
            var fonts = SystemFontCollection.Create([directory]);
            var face = fonts.Match(familyName, weight: 700); // the closest face of the family, as CSS chooses it
            return face is null ? null : string.Create(CultureInfo.InvariantCulture, $"{face.FamilyName} {face.SubfamilyName}, weight {face.Weight}, face {face.FaceIndex} of {Path.GetFileName(face.FilePath)}");
        }
        #endregion

        Assert.Equal("Noto Sans Regular, weight 400, face 0 of NotoSans-Regular.subset.ttf", FindFont(directory, "noto sans"));
        Assert.Null(FindFont(directory, "Arial"));
    }

    [Fact]
    public void Documentation_AfmStandardFont()
    {
        #region AfmFontMetrics_StandardFont
        // The metrics of the 14 standard fonts of PDF are embedded
        var helvetica = AfmFontMetrics.GetStandardFont("Helvetica-Bold")!;

        // The width of a text at 12 points: the widths are in 1/1000 of the point size
        var units = 0.0;
        string? previous = null;
        foreach (var character in "Total")
        {
            var metrics = helvetica.GetCharacterByCode(character)!; // the codes of the standard encoding of the font
            units += helvetica.GetWidth(metrics)!.Value.X;
            if (previous is not null)
                units += helvetica.GetKerning(previous, metrics.Name!).X;

            previous = metrics.Name;
        }

        Assert.Equal(27.708, units * 12 / 1000);
        Assert.HasCount(14, AfmFontMetrics.StandardFontNames);
        #endregion
    }

    [Fact]
    public void Documentation_AdobeGlyphList()
    {
        #region AdobeGlyphList_GlyphNames
        // The text of the glyph names of PostScript fonts, such as the names of the characters of an AFM file
        Assert.Equal("\u00E9", AdobeGlyphList.ToUnicode("eacute"));
        Assert.Equal("ffi", AdobeGlyphList.ToUnicode("f_f_i")); // a ligature names its components
        Assert.Equal("a", AdobeGlyphList.ToUnicode("a.sc")); // a variant has the characters of its base name
        Assert.Equal("\u2701", AdobeGlyphList.ToUnicode("a1", zapfDingbats: true)); // the names of ITC Zapf Dingbats

        // A character map maps one character to a glyph: a ligature or a variant has no character
        Assert.True(AdobeGlyphList.TryGetCodePoint("uni20AC", out var euro));
        Assert.Equal(0x20AC, euro);
        Assert.False(AdobeGlyphList.TryGetCodePoint("f_f_i", out _));
        #endregion
    }

    [Theory]
    [InlineData("A", "A")]
    [InlineData("eacute", "\u00E9")]
    [InlineData("uni20AC", "\u20AC")]
    [InlineData("uni0041uni0042", null)]
    [InlineData("uni00410042", "AB")]
    [InlineData("u1F600", "\U0001F600")]
    [InlineData("f_f_i", "ffi")]
    [InlineData("a.sc", "a")]
    [InlineData("f_i.alt", "fi")]
    [InlineData("g42", null)]
    [InlineData("uniD800", null)]
    [InlineData("u110000", null)]
    [InlineData("dalethatafpatah", "\u05D3\u05B2")]
    [InlineData("", null)]
    public void AdobeGlyphListToUnicode(string name, string? expected) => Assert.Equal(expected, AdobeGlyphList.ToUnicode(name));

    [Fact]
    public void AdobeGlyphListZapfDingbats()
    {
        Assert.Equal("\u2701", AdobeGlyphList.ToUnicode("a1", zapfDingbats: true));
        Assert.Null(AdobeGlyphList.ToUnicode("a1"));
        Assert.Equal("A", AdobeGlyphList.ToUnicode("A", zapfDingbats: true));
    }

    [Theory]
    [InlineData("glyphlist.txt", false)]
    [InlineData("zapfdingbats.txt", true)]
    public void AdobeGlyphListHasEveryNameOfItsLists(string fileName, bool zapfDingbats)
    {
        // The lists are searched in place (sorted names, not a dictionary): every line of the vendored file, which the
        // test project embeds, gives its characters
        using var stream = typeof(FontTests).Assembly.GetManifestResourceStream("GlyphList/" + fileName) ?? throw new InvalidOperationException(fileName + " is not embedded");
        using var reader = new StreamReader(stream, Encoding.ASCII);
        var count = 0;
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0 || line[0] == '#')
                continue;

            var parts = line.Split(';');
            var codePoints = parts[1].Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(value => int.Parse(value, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture)).ToArray();
            var expected = string.Concat(codePoints.Select(char.ConvertFromUtf32));
            Assert.Equal(expected, AdobeGlyphList.ToUnicode(parts[0], zapfDingbats), parts[0]);
            Assert.Same(AdobeGlyphList.ToUnicode(parts[0], zapfDingbats), AdobeGlyphList.ToUnicode(parts[0], zapfDingbats));
            if (!zapfDingbats)
            {
                Assert.Equal(codePoints.Length is 1, AdobeGlyphList.TryGetCodePoint(parts[0], out var codePoint), parts[0]);
                Assert.Equal(codePoints.Length is 1 ? codePoints[0] : 0, codePoint, parts[0]);
            }

            count++;
        }

        Assert.Equal(zapfDingbats ? 201 : 4281, count);
        Assert.Null(AdobeGlyphList.ToUnicode("zzzzzz", zapfDingbats));
        Assert.Null(AdobeGlyphList.ToUnicode("A\u00E9", zapfDingbats));
        Assert.False(AdobeGlyphList.TryGetCodePoint("", out _));
    }

    [Theory]
    [InlineData("A", 0x41)]
    [InlineData("eacute", 0xE9)]
    [InlineData("uni20AC", 0x20AC)]
    [InlineData("u1F600", 0x1F600)]
    [InlineData("u10FFFF", 0x10FFFF)]
    [InlineData("uni20ac", null)]
    [InlineData("u110000", null)]
    [InlineData("uniD800", null)]
    [InlineData("uD800", null)]
    [InlineData("uni00410042", null)]
    [InlineData("f_f_i", null)]
    [InlineData("a.sc", null)]
    [InlineData("dalethatafpatah", null)]
    [InlineData("g42", null)]
    [InlineData("", null)]
    public void AdobeGlyphListTryGetCodePoint(string name, int? expected)
    {
        var found = AdobeGlyphList.TryGetCodePoint(name, out var codePoint);
        Assert.Equal(expected, found ? codePoint : null);
    }

    #region Fonts_SvgPathSink
    // Writes an outline as the data of an SVG path, in font units. The y axis of a font goes up, the one of SVG down.
    private sealed class SvgPathSink : OutlineSink
    {
        private readonly StringBuilder _path = new();

        public override void MoveTo(double x, double y) => Append('M', x, y);

        public override void LineTo(double x, double y) => Append('L', x, y);

        public override void QuadraticTo(double controlX, double controlY, double x, double y) => Append('Q', controlX, controlY, x, y);

        public override void CubicTo(double control1X, double control1Y, double control2X, double control2Y, double x, double y) => Append('C', control1X, control1Y, control2X, control2Y, x, y);

        public override void Close() => _path.Append('Z');

        public override string ToString() => _path.ToString();

        private void Append(char command, params ReadOnlySpan<double> coordinates)
        {
            _path.Append(command);
            for (var i = 0; i < coordinates.Length; i += 2)
            {
                _path.Append(CultureInfo.InvariantCulture, $"{(i > 0 ? " " : "")}{coordinates[i]} {0 - coordinates[i + 1]}");
            }
        }
    }
    #endregion

    [Fact]
    public void TheHintedOutlinesOfALayoutHoldAFewCoordinatesForEachOperationOfAGlyph()
    {
        // B is a rectangle of 10 coordinates (a move and four lines), hinted once at each size. The budget of a glyph of 10
        // operations allows the hinted outlines of a layout 160 coordinates: B at 16 sizes, not at 17.
        var font = Font.Load(FontSamples.Boxes().Build(), new FontLoadOptions { Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxGlyphComplexity = 10 } } });
        static RichText Sizes(Font font, int count)
        {
            var builder = new RichTextBuilder();
            for (var i = 0; i < count; i++)
            {
                builder.Append("B", new TextStyle(font, 10 + i));
            }

            return builder.Build();
        }

        var options = new TextLayoutOptions { Hinting = TextHinting.Light };
        Assert.NotEqual(0, TextLayout.Create(Sizes(font, 16), options).Width);
        var exception = Assert.Throws<ImageResourceLimitException>(() => TextLayout.Create(Sizes(font, 17), options));
        Assert.Equal(ImageResourceLimitKind.GlyphComplexity, exception.Kind);
    }

    [Fact]
    public void TheOutlinesOfALayoutHoldAFewCoordinatesForEachOperationOfAGlyph()
    {
        // The outlines of the distinct glyphs of a layout are recorded once, in font units: B is a rectangle of 10
        // coordinates (a move and four lines) and the glyphs of each size are distinct. The budget of a glyph of 10
        // operations allows the outlines of a layout 160 coordinates: B at 16 sizes, not at 17.
        var font = Font.Load(FontSamples.Boxes().Build(), new FontLoadOptions { Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxGlyphComplexity = 10 } } });
        static RichText Sizes(Font font, int count)
        {
            var builder = new RichTextBuilder();
            for (var i = 0; i < count; i++)
            {
                builder.Append("B", new TextStyle(font, 10 + i));
            }

            return builder.Build();
        }

        Assert.NotEqual(0, TextLayout.Create(Sizes(font, 16)).Width);
        var exception = Assert.Throws<ImageResourceLimitException>(() => TextLayout.Create(Sizes(font, 17)));
        Assert.Equal(ImageResourceLimitKind.GlyphComplexity, exception.Kind);
    }

    [Fact]
    public void TheInstructionsOfAGlyphMoveItsPointsToTheGrid()
    {
        // At 12 pixels per em, B is (0.75, 0)-(5.25, 6): MDAP[1] rounds its four points along the x axis.
        var font = LoadHinted([0x01, 0xB3, 0, 1, 2, 3, 0x2F, 0x2F, 0x2F, 0x2F]);
        var full = TextLayout.Create("B", new TextStyle(font, 12), new TextLayoutOptions { Hinting = TextHinting.Full });
        Assert.Equal(1, full.InkBounds.Left);
        Assert.Equal(5, full.InkBounds.Right);
        Assert.Equal(6, full.Width);

        // Light hinting does not run the instructions and only moves the outline vertically.
        var light = TextLayout.Create("B", new TextStyle(font, 12), new TextLayoutOptions { Hinting = TextHinting.Light });
        Assert.Equal(0.75, light.InkBounds.Left, 1e-9);
        Assert.Equal(5.25, light.InkBounds.Right, 1e-9);

        var none = TextLayout.Create("B", new TextStyle(font, 12));
        Assert.Equal(0.75, none.InkBounds.Left, 1e-9);
        Assert.Equal(5.25, none.InkBounds.Right, 1e-9);
    }

    [Fact]
    public void InstructionsThatLoopForeverExceedTheComplexityLimit()
    {
        // PUSHW -3, JMPR: a jump back to the push, forever.
        byte[] loop = [0xB8, 0xFF, 0xFD, 0x1C];
        var options = new TextLayoutOptions { Hinting = TextHinting.Full };
        var exception = Assert.Throws<ImageResourceLimitException>(() => TextLayout.Create("B", new TextStyle(LoadHinted(loop), 12), options));
        Assert.Equal(ImageResourceLimitKind.GlyphComplexity, exception.Kind);
        Assert.Equal(ImageResourceLimits.DefaultMaxGlyphComplexity, exception.Limit);

        // The control value program is bounded the same way, and so is a function that calls itself in a loop.
        exception = Assert.Throws<ImageResourceLimitException>(() => TextLayout.Create("B", new TextStyle(LoadHinted([], prep: loop), 12), options));
        Assert.Equal(ImageResourceLimitKind.GlyphComplexity, exception.Kind);

        // 32,767 calls of a function that calls an empty function 32,767 times: the calls are charged as they run.
        byte[] fpgm = [0xB0, 0, 0x2C, 0x2D, 0xB0, 1, 0x2C, 0xB8, 0x7F, 0xFF, 0xB0, 0, 0x2A, 0x2D];
        exception = Assert.Throws<ImageResourceLimitException>(() => TextLayout.Create("B", new TextStyle(LoadHinted([0xB8, 0x7F, 0xFF, 0xB0, 1, 0x2A], fpgm, functions: 2), 12), options));
        Assert.Equal(ImageResourceLimitKind.GlyphComplexity, exception.Kind);

        // Without hinting, the instructions are never run.
        Assert.Equal(6, TextLayout.Create("B", new TextStyle(LoadHinted(loop, prep: loop), 12)).Width);
    }

    [Theory]
    [InlineData("recursion")]
    [InlineData("stack")]
    [InlineData("storage")]
    [InlineData("point")]
    [InlineData("opcode")]
    [InlineData("truncated")]
    public void AGlyphWhoseInstructionsBreakARuleIsDrawnWithoutHinting(string rule)
    {
        // The stack holds what maxp declares and 32 more values, the storage area and the functions what it declares,
        // and calls are nested at most 64 deep. An opcode that is no instruction (0x28) stops the glyph program, even
        // after it rounded the points.
        var font = rule switch
        {
            "recursion" => LoadHinted([0xB0, 0, 0x2B], fpgm: [0xB0, 0, 0x2C, 0xB0, 0, 0x2B, 0x2D], functions: 1),
            "stack" => LoadHinted([0x40, 40, .. new byte[40]], stack: 7),
            "storage" => LoadHinted([0xB1, 5, 1, 0x42], storage: 5),
            "point" => LoadHinted([0x01, 0xB0, 9, 0x2F]),
            "opcode" => LoadHinted([0x01, 0xB3, 0, 1, 2, 3, 0x2F, 0x2F, 0x2F, 0x2F, 0xB0, 0, 0x28]),
            _ => LoadHinted([0xB2, 0, 1]),
        };

        var layout = TextLayout.Create("B", new TextStyle(font, 12), new TextLayoutOptions { Hinting = TextHinting.Full });
        Assert.Equal(0.75, layout.InkBounds.Left, 1e-9);
        Assert.Equal(5.25, layout.InkBounds.Right, 1e-9);

        // The advance is still a whole number of pixels.
        Assert.Equal(6, layout.Width);
    }

    [Fact]
    public void AFontWhoseProgramsBreakARuleIsHintedWithoutItsInstructions()
    {
        // POP on an empty stack in the control value program: the font is hinted as without instructions.
        var font = LoadHinted([0x01, 0xB3, 0, 1, 2, 3, 0x2F, 0x2F, 0x2F, 0x2F], prep: [0x21]);
        var layout = TextLayout.Create("B", new TextStyle(font, 12), new TextLayoutOptions { Hinting = TextHinting.Full });
        Assert.Equal(0.75, layout.InkBounds.Left, 1e-9);
        Assert.Equal(5.25, layout.InkBounds.Right, 1e-9);
    }

    [Theory]
    [InlineData(0x64)]
    [InlineData(0x65)]
    public void TheAbsoluteValueAndTheNegationOfTheSmallestIntegerWrapAround(byte opcode)
    {
        // PUSHW -32768 16384, MUL, PUSHW 16384, MUL: -2^31. As in FreeType, ABS and NEG leave it negative, so the
        // points are rounded only when LT says it is below 0.
        var font = LoadHinted([0xB9, 0x80, 0x00, 0x40, 0x00, 0x63, 0xB8, 0x40, 0x00, 0x63, opcode, 0xB0, 0, 0x50, 0x58, 0x01, 0xB3, 0, 1, 2, 3, 0x2F, 0x2F, 0x2F, 0x2F, 0x59]);
        var layout = TextLayout.Create("B", new TextStyle(font, 12), new TextLayoutOptions { Hinting = TextHinting.Full });
        Assert.Equal(1, layout.InkBounds.Left);
        Assert.Equal(5, layout.InkBounds.Right);
    }

    [Fact]
    public void TheIntersectionOfLinesWhoseProductsDoNotFitInALongIsComputed()
    {
        // Twilight point 1 is moved to (-2^31, -2^31) with SHPIX, so that the differences of the coordinates of the
        // lines of ISECT, between twilight points 1 and 0, are all -2^31: the sum of their products is 2^63.
        byte[] minimum = [0xB9, 0x80, 0x00, 0x40, 0x00, 0x63, 0xB8, 0x40, 0x00, 0x63];
        byte[] instructions =
        [
            0xB0, 0, 0x16,
            0xB0, 1, .. minimum, 0x05, 0x38,
            0xB0, 1, .. minimum, 0x04, 0x38,
            0xB4, 0, 1, 0, 1, 0, 0x0F,
            0xB0, 1, 0x16,
            0x01, 0xB3, 0, 1, 2, 3, 0x2F, 0x2F, 0x2F, 0x2F,
        ];

        var layout = TextLayout.Create("B", new TextStyle(LoadHinted(instructions, twilight: 2), 12), new TextLayoutOptions { Hinting = TextHinting.Full });
        Assert.Equal(1, layout.InkBounds.Left);
        Assert.Equal(5, layout.InkBounds.Right);
    }

    [Theory]
    [InlineData(10, 20, 3, 67)]
    [InlineData(-10, 20, 3, -67)]
    [InlineData(long.MinValue, 1, 1, int.MinValue)]
    [InlineData(long.MinValue, -1, 1, int.MaxValue)]
    [InlineData(long.MaxValue, long.MaxValue, 1, int.MaxValue)]
    [InlineData(long.MinValue, long.MinValue, long.MinValue, int.MinValue)]
    [InlineData(3, long.MaxValue, long.MaxValue, 3)]
    [InlineData(long.MinValue, long.MinValue, 0, int.MaxValue)]
    [InlineData(long.MinValue, long.MaxValue, 0, int.MinValue)]
    public void MultiplyDivideSaturatesWhenTheProductDoesNotFitInALong(long a, long b, long c, int expected)
    {
        Assert.Equal(expected, Fonts.TrueTypeInterpreter.MultiplyDivide(a, b, c));
    }

    [Fact]
    public void TheStorageOfTheInstructionsIsChargedToTheAllocationLimit()
    {
        // The largest sizes maxp can declare: about 2 MiB of twilight points, storage, functions and stack.
        byte[] instructions = [0x01, 0xB3, 0, 1, 2, 3, 0x2F, 0x2F, 0x2F, 0x2F];
        var layout = TextLayout.Create("B", new TextStyle(LoadHinted(instructions, twilight: 65535, storage: 65535, functions: 65535, stack: 65535), 12), new TextLayoutOptions { Hinting = TextHinting.Full });
        Assert.Equal(1, layout.InkBounds.Left);

        var small = new FontLoadOptions { Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxLiveAllocationBytes = 256 * 1024 } } };
        var unhinted = TextLayout.Create("B", new TextStyle(LoadHinted(instructions, twilight: 65535, storage: 65535, functions: 65535, stack: 65535, options: small), 12));
        Assert.Equal(6, unhinted.Width);
        var exception = Assert.Throws<ImageResourceLimitException>(() => TextLayout.Create("B", new TextStyle(LoadHinted(instructions, twilight: 65535, storage: 65535, functions: 65535, stack: 65535, options: small), 12), new TextLayoutOptions { Hinting = TextHinting.Full }));
        Assert.Equal(ImageResourceLimitKind.LiveAllocationBytes, exception.Kind);
    }

    [Fact]
    public void TheStateTheInstructionsOfAGlyphChangeIsRestoredAndCharged()
    {
        // B rounds its points only while the storage location 0 is 0, as the control value program leaves it, then
        // writes the locations 0 and 32,767: the 32,768 locations between them are restored after the glyph, and
        // charged to its budget.
        byte[] instructions = [0xB0, 0, 0x43, 0x58, 0x1B, 0x01, 0xB3, 0, 1, 2, 3, 0x2F, 0x2F, 0x2F, 0x2F, 0x59, 0xB1, 0, 7, 0x42, 0xB9, 0x7F, 0xFF, 0, 7, 0x42];
        var face = LoadHinted(instructions, storage: 65535).Face;
        using var scratch = new GlyphScratch(face.Data.Environment.CreateAllocator("test"));
        using var hinter = GlyphHinter.Create(face, 12, GlyphHinting.Full, scratch, face.Data.Environment.CreateAllocator("hinter"));
        var first = new PointRecorder();
        var budget = new GlyphBudget(new FontResourceLimits { MaxGlyphComplexity = 40_000 });
        hinter.DecodeOutline(3, first, scratch, ref budget);
        Assert.Equal(1, first.Points[0].X * 12 / 1024, 1e-9);

        var second = new PointRecorder();
        budget = new GlyphBudget(new FontResourceLimits { MaxGlyphComplexity = 40_000 });
        hinter.DecodeOutline(3, second, scratch, ref budget);
        Assert.Equal(first.Points, second.Points);

        budget = new GlyphBudget(new FontResourceLimits { MaxGlyphComplexity = 32_768 });
        var exception = Assert.Throws<FontResourceLimitException>(() => hinter.DecodeOutline(3, new PointRecorder(), scratch, ref budget));
        Assert.Equal(FontResourceLimitKind.GlyphComplexity, exception.Kind);

        // The failed glyph restored the state too.
        var third = new PointRecorder();
        budget = new GlyphBudget(new FontResourceLimits { MaxGlyphComplexity = 40_000 });
        hinter.DecodeOutline(3, third, scratch, ref budget);
        Assert.Equal(first.Points, third.Points);
    }

    [Fact]
    public void TheValuesTheInstructionsPushAndMoveAreCharged()
    {
        // NPUSHB of 200 values, NPUSHW of 200 values, then MINDEX of the 400th value and CLEAR: 1,000 values.
        byte[] program = [0x40, 200, .. new byte[200], 0x41, 200, .. new byte[400], 0xB8, 400 >> 8, 400 & 0xFF, 0x26, 0x22];
        Assert.InRange(GetUsed(LoadHinted(program, stack: 500).Face, 3), 790, 850);

        // GETVARIATION pushes the coordinate of each of the two axes.
        var builder = FontSamples.Variable();
        builder.Glyphs[2].Instructions = [];
        var baseline = GetUsed(LoadVariable(), 2);
        builder.Glyphs[2].Instructions = [.. Enumerable.Repeat((byte[])[0x91, 0x22], 100).SelectMany(static value => value)];
        Assert.Equal(baseline + (100 * 4), GetUsed(LoadVariable(), 2));

        FontFace LoadVariable()
        {
            var tables = builder.BuildTables();
            tables["prep"] = [0xB0, 0, 0x21];
            BinaryPrimitives.WriteUInt16BigEndian(tables["maxp"].AsSpan(24), 16);
            return Font.Load(FontBuilder.WriteSfnt(tables)).Face;
        }

        static long GetUsed(FontFace face, int glyph)
        {
            using var scratch = new GlyphScratch(face.Data.Environment.CreateAllocator("test"));
            using var hinter = Fonts.TrueTypeHinter.Create(face, 12, face.Data.Environment.CreateAllocator("hinter"));
            Assert.NotNull(hinter);
            var budget = new GlyphBudget(FontResourceLimits.Default);
            Assert.True(hinter.TryHint(glyph, scratch, ref budget));
            return budget.Used;
        }
    }

    [Fact]
    public void ASizeWhoseScaleIsNotAFixedPointNumberIsDrawnWithoutInstructions()
    {
        // With 16 units per em, a unit is 512 pixels at a size of 8,192: 32,768 units of 26.6, which is not a 16.16 number.
        var builder = new FontBuilder { UnitsPerEm = 16, CmapFormats = FontCmapFormats.Format4 };
        builder.AddGlyph(FontGlyph.Empty(16));
        var glyph = builder.AddGlyph(FontGlyph.Rectangle(16, 2, 0, 14, 12), 'A');
        builder.Glyphs[glyph].Instructions = [0x01, 0xB3, 0, 1, 2, 3, 0x2F, 0x2F, 0x2F, 0x2F];
        var tables = builder.BuildTables();
        tables["prep"] = [0xB0, 0, 0x21];
        var face = Font.Load(FontBuilder.WriteSfnt(tables)).Face;
        foreach (var (size, hinting) in new[] { (100, GlyphHinting.Full), (4096, GlyphHinting.Full), (8192, GlyphHinting.Light), (100_000, GlyphHinting.Light) })
        {
            using var scratch = new GlyphScratch(face.Data.Environment.CreateAllocator("test"));
            using var hinter = GlyphHinter.Create(face, size, GlyphHinting.Full, scratch, face.Data.Environment.CreateAllocator("hinter"));
            Assert.Equal(hinting, hinter.Hinting);
            var recorder = new PointRecorder();
            var budget = new GlyphBudget(FontResourceLimits.Default);
            hinter.DecodeOutline(glyph, recorder, scratch, ref budget);
            Assert.Equal(2, recorder.Points.Min(static point => point.X), 0.1);
            Assert.Equal(14, recorder.Points.Max(static point => point.X), 0.1);
        }
    }

    /// <summary>
    /// Loads the boxes font with TrueType instructions: those of B, a font program, a control value program (by default
    /// one that does nothing) and the sizes maxp declares for them.
    /// </summary>
    private static Font LoadHinted(byte[] instructions, byte[]? fpgm = null, byte[]? prep = null, int functions = 0, int storage = 0, int stack = 0, int twilight = 0, FontLoadOptions? options = null)
    {
        var builder = FontSamples.Boxes();
        builder.Glyphs[3].Instructions = instructions;
        var tables = builder.BuildTables();
        tables["prep"] = prep ?? [0xB0, 0, 0x21];
        if (fpgm is not null)
        {
            tables["fpgm"] = fpgm;
        }

        var maxp = tables["maxp"];
        BinaryPrimitives.WriteUInt16BigEndian(maxp.AsSpan(16), (ushort)twilight);
        BinaryPrimitives.WriteUInt16BigEndian(maxp.AsSpan(18), (ushort)storage);
        BinaryPrimitives.WriteUInt16BigEndian(maxp.AsSpan(20), (ushort)functions);
        BinaryPrimitives.WriteUInt16BigEndian(maxp.AsSpan(24), (ushort)stack);
        return Font.Load(FontBuilder.WriteSfnt(tables), options);
    }

    /// <summary>
    /// Writes a collection whose faces are the tables of one font, followed by 1 MiB of padding: one directory for every
    /// face, or a directory per face, each one with a name table longer by a step than the one of the face before.
    /// </summary>
    private static byte[] WriteOverlappingCollection(int count, bool sharedDirectory, int nameStep)
    {
        var font = FontSamples.Boxes().Build();
        var directoryLength = 12 + (BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4)) * 16);
        var directories = sharedDirectory ? 1 : count;
        var start = 12 + (count * 4) + (directories * directoryLength);
        var file = new byte[start + font.Length + (1024 * 1024)];
        "ttcf"u8.CopyTo(file);
        BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(4), 1);
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(8), (uint)count);
        for (var i = 0; i < count; i++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(12 + (i * 4)), (uint)(12 + (count * 4) + ((sharedDirectory ? 0 : i) * directoryLength)));
        }

        for (var i = 0; i < directories; i++)
        {
            var directory = file.AsSpan(12 + (count * 4) + (i * directoryLength), directoryLength);
            font.AsSpan(0, directoryLength).CopyTo(directory);
            for (var record = directory[12..]; !record.IsEmpty; record = record[16..])
            {
                BinaryPrimitives.WriteUInt32BigEndian(record[8..], BinaryPrimitives.ReadUInt32BigEndian(record[8..]) + (uint)start);
                if (record[..4].SequenceEqual("name"u8))
                {
                    BinaryPrimitives.WriteUInt32BigEndian(record[12..], BinaryPrimitives.ReadUInt32BigEndian(record[12..]) + (uint)(i * nameStep));
                }
            }
        }

        font.CopyTo(file.AsSpan(start));
        return file;
    }

    private static FontFace LoadWithCharacterMap(byte[] table)
    {
        var builder = FontSamples.Boxes();
        builder.RawTables["cmap"] = table;
        return FontLoader.Load(builder.Build(), new PooledFontEnvironment(FontResourceLimits.Default, 1024 * 1024))[0];
    }

    /// <summary>Checks that the ranges of the characters of a face are sorted, disjoint, and the ones the face maps to a glyph.</summary>
    /// <returns>The number of characters.</returns>
    private static int AssertCharacterMap(FontFace face)
    {
        Assert.True(face.TryGetTable(FontTags.Cmap, out var table));
        var ranges = CmapTable.Read(table, face.GlyphCount).GetCoveredRanges();
        var covered = new HashSet<int>();
        var previous = -2;
        for (var i = 0; i < ranges.Length; i += 2)
        {
            Assert.True(ranges[i] > previous + 1 && ranges[i + 1] >= ranges[i]);
            previous = ranges[i + 1];
            covered.UnionWith(Enumerable.Range(ranges[i], ranges[i + 1] - ranges[i] + 1));
        }

        var count = 0;
        for (var codePoint = 0; codePoint <= 0x10FFFF; codePoint++)
        {
            var isMapped = face.MapCodePoint(codePoint) != 0;
            count += isMapped ? 1 : 0;
            if (isMapped != covered.Contains(codePoint))
                Assert.Fail($"U+{codePoint:X4}");
        }

        return count;
    }

    private static byte[] WriteCharacterMaps(params (int Platform, int Encoding, byte[] Subtable)[] subtables)
    {
        // A subtable given several times is written once
        var result = new List<byte>(new byte[4 + (subtables.Length * 8)]);
        var offsets = new Dictionary<byte[], int>(ReferenceEqualityComparer.Instance);
        var records = new byte[4 + (subtables.Length * 8)];
        BinaryPrimitives.WriteUInt16BigEndian(records.AsSpan(2), (ushort)subtables.Length);
        for (var i = 0; i < subtables.Length; i++)
        {
            if (!offsets.TryGetValue(subtables[i].Subtable, out var offset))
            {
                offset = result.Count;
                offsets.Add(subtables[i].Subtable, offset);
                result.AddRange(subtables[i].Subtable);
            }

            BinaryPrimitives.WriteUInt16BigEndian(records.AsSpan(4 + (i * 8)), (ushort)subtables[i].Platform);
            BinaryPrimitives.WriteUInt16BigEndian(records.AsSpan(6 + (i * 8)), (ushort)subtables[i].Encoding);
            BinaryPrimitives.WriteUInt32BigEndian(records.AsSpan(8 + (i * 8)), (uint)offset);
        }

        return [.. records, .. result.Skip(records.Length)];
    }

    private static byte[] WriteFormat0(byte[] glyphs)
    {
        var result = new byte[6 + 256];
        BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(2), (ushort)result.Length);
        glyphs.CopyTo(result, 6);
        return result;
    }

    /// <summary>Writes a format 4 subtable with the segments as they are given: each one maps consecutive characters to consecutive glyphs.</summary>
    private static byte[] WriteFormat4(params (int Start, int End, int Glyph)[] segments)
    {
        var count = segments.Length;
        var result = new byte[16 + (count * 8)];
        BinaryPrimitives.WriteUInt16BigEndian(result, 4);
        BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(2), (ushort)result.Length);
        BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(6), (ushort)(count * 2));
        for (var i = 0; i < count; i++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(14 + (i * 2)), (ushort)segments[i].End);
            BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(16 + (count * 2) + (i * 2)), (ushort)segments[i].Start);
            BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(16 + (count * 4) + (i * 2)), (ushort)(segments[i].Glyph - segments[i].Start));
        }

        return result;
    }

    /// <summary>Writes a subtable of the format 12 or 13 with the groups as they are given.</summary>
    private static byte[] WriteGroups(int format, params (uint Start, uint End, int Glyph)[] groups)
    {
        var result = new byte[16 + (groups.Length * 12)];
        BinaryPrimitives.WriteUInt16BigEndian(result, (ushort)format);
        BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(4), (uint)result.Length);
        BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(12), (uint)groups.Length);
        for (var i = 0; i < groups.Length; i++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(16 + (i * 12)), groups[i].Start);
            BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(20 + (i * 12)), groups[i].End);
            BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(24 + (i * 12)), (uint)groups[i].Glyph);
        }

        return result;
    }

    private static byte[] WriteNameTable(params (int Platform, int Encoding, int Language, int Id, string Value)[] records)
    {
        var header = new List<byte>();
        var storage = new List<byte>();
        void UInt16(List<byte> target, int value)
        {
            target.Add((byte)(value >> 8));
            target.Add((byte)value);
        }

        UInt16(header, 0);
        UInt16(header, records.Length);
        UInt16(header, 6 + (records.Length * 12));
        foreach (var (platform, encoding, language, id, value) in records)
        {
            var data = Encoding.BigEndianUnicode.GetBytes(value);
            UInt16(header, platform);
            UInt16(header, encoding);
            UInt16(header, language);
            UInt16(header, id);
            UInt16(header, data.Length);
            UInt16(header, storage.Count);
            storage.AddRange(data);
        }

        return [.. header, .. storage];
    }

    /// <summary>Moves the strings of the records of the <c>name</c> table of a font that have one of the values outside the table.</summary>
    private static byte[] MoveNamesOutsideTheTable(byte[] font, params string[] values)
    {
        var result = (byte[])font.Clone();
        var tableCount = BinaryPrimitives.ReadUInt16BigEndian(result.AsSpan(4));
        for (var i = 0; i < tableCount; i++)
        {
            var directoryRecord = result.AsSpan(12 + (i * 16), 16);
            if (!directoryRecord[..4].SequenceEqual("name"u8))
                continue;

            var table = result.AsSpan((int)BinaryPrimitives.ReadUInt32BigEndian(directoryRecord[8..]), (int)BinaryPrimitives.ReadUInt32BigEndian(directoryRecord[12..]));
            var storage = BinaryPrimitives.ReadUInt16BigEndian(table[4..]);
            var moved = 0;
            for (var j = 0; j < BinaryPrimitives.ReadUInt16BigEndian(table[2..]); j++)
            {
                var record = table.Slice(6 + (j * 12), 12);
                var data = table.Slice(storage + BinaryPrimitives.ReadUInt16BigEndian(record[10..]), BinaryPrimitives.ReadUInt16BigEndian(record[8..]));
                var value = BinaryPrimitives.ReadUInt16BigEndian(record) == 1 ? Encoding.Latin1.GetString(data) : Encoding.BigEndianUnicode.GetString(data);
                if (values.Contains(value, StringComparer.Ordinal))
                {
                    BinaryPrimitives.WriteUInt16BigEndian(record[10..], (ushort)(table.Length - storage));
                    moved++;
                }
            }

            Assert.Equal(values.Length, moved);
            return result;
        }

        throw new ArgumentException("The font has no name table", nameof(font));
    }

    // Short reads, as a network stream does.
    private static RestrictedStream CreateNonSeekableStream(byte[] data)
    {
        return new RestrictedStream(new MemoryStream(data), new RestrictedStreamOptions
        {
            AllowReading = true,
            AllowSynchronousCalls = true,
            AllowAsynchronousCalls = true,
            MaxReadLength = 100,
        });
    }

    [Fact]
    public void CompressedResource_ReadsEveryResourceOfTheBuild()
    {
        var assembly = typeof(Meziantou.Framework.Fonts.AfmFontMetrics).Assembly;
        var count = 0;
        foreach (var name in assembly.GetManifestResourceNames())
        {
            var expected = ReadContentWithZipArchive(assembly, name);
            if (expected is null)
                continue;

            using var stream = CompressedResource.Open(assembly, name);
            Assert.Equal(expected, ReadAllBytes(stream));
            count++;
        }

        // The 2 glyph lists: the metrics of the standard fonts are a byte literal
        Assert.Equal(2, count);
        Assert.Null(CompressedResource.TryOpen(assembly, "missing"));
        Assert.Throws<InvalidOperationException>(() => CompressedResource.Open(assembly, "missing"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(100_000)]
    public void CompressedResource_ReadsTheArchivesOfZipArchive(int length)
    {
        var content = new byte[length];
        // Half noise, half zeros: Deflate compresses the zeros only
        for (var i = 0; i < length / 2; i++)
        {
            content[i] = (byte)(((uint)i * 2654435761u) >> 24);
        }

        var archive = CreateCompressedResource(content);

        // An empty entry is stored, the others are compressed with Deflate
        Assert.Equal(length is 0 ? 0 : 8, BinaryPrimitives.ReadUInt16LittleEndian(archive.AsSpan(8)));
        Assert.Equal(content, CompressedResource.ReadContent(new MemoryStream(archive), "resource"));
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("truncated header")]
    [InlineData("signature")]
    [InlineData("encrypted")]
    [InlineData("data descriptor")]
    [InlineData("zip64")]
    [InlineData("method")]
    [InlineData("stored sizes")]
    [InlineData("name past the end")]
    [InlineData("truncated data")]
    [InlineData("invalid Deflate data")]
    [InlineData("uncompressed size too small")]
    [InlineData("uncompressed size too large")]
    [InlineData("uncompressed size beyond the ratio of Deflate")]
    [InlineData("compressed size too large")]
    [InlineData("two entries")]
    public void CompressedResource_RejectsInvalidArchives(string mutation)
    {
        var archive = CreateCompressedResource(Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("StartFontMetrics 4.1\n", 100))));
        var header = archive.AsSpan();
        var compressedSize = BinaryPrimitives.ReadUInt32LittleEndian(header[18..]);
        var uncompressedSize = BinaryPrimitives.ReadUInt32LittleEndian(header[22..]);
        switch (mutation)
        {
            case "empty":
                archive = [];
                break;
            case "truncated header":
                archive = archive[..20];
                break;
            case "signature":
                header[0] = (byte)'X';
                break;
            case "encrypted":
                header[6] |= 0x01;
                break;
            case "data descriptor":
                header[6] |= 0x08;
                break;
            case "zip64":
                BinaryPrimitives.WriteUInt32LittleEndian(header[18..], uint.MaxValue);
                break;
            case "method":
                BinaryPrimitives.WriteUInt16LittleEndian(header[8..], 14); // LZMA
                break;
            case "stored sizes":
                BinaryPrimitives.WriteUInt16LittleEndian(header[8..], 0);
                break;
            case "name past the end":
                BinaryPrimitives.WriteUInt16LittleEndian(header[26..], ushort.MaxValue);
                break;
            case "truncated data":
                archive = archive[..(30 + 7 + 10)];
                break;
            case "invalid Deflate data":
                header[30 + 7] = 0xFF; // A block of the reserved type 3
                break;
            case "uncompressed size too small":
                BinaryPrimitives.WriteUInt32LittleEndian(header[22..], uncompressedSize - 1);
                break;
            case "uncompressed size too large":
                BinaryPrimitives.WriteUInt32LittleEndian(header[22..], uncompressedSize + 1);
                break;
            case "uncompressed size beyond the ratio of Deflate":
                BinaryPrimitives.WriteUInt32LittleEndian(header[22..], (compressedSize * 1032) + 1);
                break;
            case "compressed size too large":
                BinaryPrimitives.WriteUInt32LittleEndian(header[18..], compressedSize + (uint)archive.Length);
                break;
            case "two entries":
                using (var stream = new MemoryStream())
                {
                    using (var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
                    {
                        WriteEntry(zip, "content", [1, 2, 3]);
                        WriteEntry(zip, "other", [4, 5, 6]);
                    }

                    archive = stream.ToArray();
                }

                break;
        }

        var exception = Assert.Throws<InvalidDataException>(() => CompressedResource.ReadContent(new MemoryStream(archive), "My.Resource"));
        Assert.StartsWith("The resource 'My.Resource' is not a compressed resource: ", exception.Message);
    }

    /// <summary>Writes a compressed resource as the build does (eng/CompressedEmbeddedResources.targets): a zip archive whose only entry is named "content".</summary>
    private static byte[] CreateCompressedResource(byte[] content)
    {
        using var stream = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteEntry(zip, "content", content);
        }

        return stream.ToArray();
    }

    private static void WriteEntry(System.IO.Compression.ZipArchive zip, string name, byte[] content)
    {
        using var entryStream = zip.CreateEntry(name, System.IO.Compression.CompressionLevel.SmallestSize).Open();
        entryStream.Write(content);
    }

    /// <summary>Reads a resource of the build with <see cref="System.IO.Compression.ZipArchive"/>, or returns <see langword="null"/> when the build did not compress it.</summary>
    private static byte[]? ReadContentWithZipArchive(System.Reflection.Assembly assembly, string name)
    {
        using var stream = assembly.GetManifestResourceStream(name)!;
        Span<byte> signature = stackalloc byte[4];
        if (stream.ReadAtLeast(signature, signature.Length, throwOnEndOfStream: false) != signature.Length || !signature.SequenceEqual("PK\u0003\u0004"u8))
            return null;

        stream.Position = 0;
        using var archive = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Read);
        if (archive.Entries is not [{ FullName: "content" } entry])
            return null;

        using var entryStream = entry.Open();
        return ReadAllBytes(entryStream);
    }

    private static byte[] ReadAllBytes(Stream stream)
    {
        using var memoryStream = new MemoryStream();
        stream.CopyTo(memoryStream);
        return memoryStream.ToArray();
    }
}
