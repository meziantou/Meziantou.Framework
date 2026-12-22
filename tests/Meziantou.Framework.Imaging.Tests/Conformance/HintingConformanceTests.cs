using System.Buffers.Binary;
using System.Text;
using Meziantou.Framework.Imaging.CorpusGenerator.Common;
using Meziantou.Framework.Imaging.TestHarness.Fixtures;

namespace Meziantou.Framework.Imaging.Tests.Conformance;

/// <summary>
/// The TrueType instructions of fonts hinted by hand, run by the library and by FreeType (version 40 interpreter, for
/// black and white pixels): every glyph of every font at every size of the suite has the points and the advance
/// FreeType gives (font-suites/truetype-hinting). The variable font of the suite is hinted at several instances: its
/// points, its phantom points and its control values vary.
/// </summary>
public sealed class HintingConformanceTests
{
    /// <summary>
    /// The points of the instances of the variable fonts that differ from FreeType, by 1/64 of a pixel each, and why.
    /// Droid Sans: points whose delta is inferred, at an instance where only one region applies: the inferred delta
    /// of the library and the one of FreeType are both within 1/64 of a unit of the exact value, on either side of a
    /// half (FreeType computes the deltas in 16.16 numbers). Roboto, glyph 5: the distance an MDRP instruction keeps
    /// from its reference, which moves on every instance, the default one excepted; not explained yet.
    /// </summary>
    private static readonly Dictionary<string, string[]> KnownDivergences = new(StringComparer.Ordinal)
    {
        ["DroidSans-Variable"] =
        [
            "instance 100 68, 9 px, glyph 80: point 20 is (53, 161, 1), expected (53, 160, 1)",
            "instance 100 68, 11 px, glyph 80: point 20 is (60, 193, 1), expected (60, 192, 1)",
            "instance 100 68, 16 px, glyph 65: point 10 is (328, 765, 0), expected (328, 764, 0)",
            "instance 100 68, 20 px, glyph 65: point 10 is (437, 893, 0), expected (437, 892, 0)",
            "instance 325 132, 11 px, glyph 4: point 0 is (423, 337, 1), expected (423, 338, 1)",
            "instance 325 132, 20 px, glyph 31: point 2 is (64, 668, 1), expected (64, 669, 1)",
        ],
    };

    public static TheoryData<string, string> Fonts() => new()
    {
        { "DroidSans", "DroidSans.subset.ttf" },
        { "OpenSans-Regular", "OpenSans-Regular.subset.ttf" },
        { "Roboto-Regular", "Roboto-Regular.subset.ttf" },
        { "DroidSans-Variable", "DroidSans-Variable.ttf" },
        { "Roboto-Variable", "Roboto-Variable.ttf" },
    };

    [Theory]
    [MemberData(nameof(Fonts))]
    public void TheHintedPointsAreThoseOfFreeType(string name, string file)
    {
        var root = FixtureRoot.GetDirectory() / "font-suites" / "truetype-hinting";
        var environment = new PooledFontEnvironment(FontResourceLimits.Default, 64 * 1024 * 1024);
        var defaultFace = FontLoader.Load(File.ReadAllBytes(root / file), environment)[0];
        var face = defaultFace;
        Assert.True(TrueTypeHinter.CanHint(face));
        using var scratch = new GlyphScratch(environment.CreateAllocator("test"));
        var allocator = environment.CreateAllocator("hinter");
        var failures = new List<string>();
        var glyphCount = 0;
        TrueTypeHinter? hinter = null;
        var size = 0;
        try
        {
            using var reader = new StreamReader(root / "expected" / (name + ".txt"));
            while (reader.ReadLine() is { } line)
            {
                var fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                switch (fields[0])
                {
                    case "instance":
                        // The values of the axes, in their units.
                        face = defaultFace.WithCoordinates(fields[1..].Select(value => int.Parse(value, CultureInfo.InvariantCulture) << 16).ToArray());
                        Assert.True(TrueTypeHinter.CanHint(face));
                        break;

                    case "size":
                        size = int.Parse(fields[1], CultureInfo.InvariantCulture);
                        hinter?.Dispose();
                        hinter = TrueTypeHinter.Create(face, size, allocator);
                        Assert.NotNull(hinter);
                        break;

                    case "g":
                        var glyph = int.Parse(fields[1], CultureInfo.InvariantCulture);
                        var advance = int.Parse(fields[2], CultureInfo.InvariantCulture);
                        var contours = fields[4..].Select(value => int.Parse(value, CultureInfo.InvariantCulture)).ToArray();
                        var points = reader.ReadLine()!.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(point => point.Split(',').Select(value => int.Parse(value, CultureInfo.InvariantCulture)).ToArray()).ToArray();
                        glyphCount++;
                        var budget = new GlyphBudget(FontResourceLimits.Default);
                        if (!hinter!.TryHint(glyph, scratch, ref budget))
                        {
                            failures.Add($"{Describe(face)}{size} px, glyph {glyph}: the instructions failed");
                            continue;
                        }

                        var difference = Compare(hinter, advance, contours, points);
                        if (difference is not null)
                        {
                            failures.Add($"{Describe(face)}{size} px, glyph {glyph}: {difference}");
                        }

                        break;
                }
            }
        }
        finally
        {
            hinter?.Dispose();
        }

        Assert.True(glyphCount > 900, $"{glyphCount} glyphs");

        // A divergence that is listed must still differ, with the same values.
        var divergences = KnownDivergences.TryGetValue(name, out var known) ? known : [];
        Assert.Empty(failures.Except(divergences, StringComparer.Ordinal));
        Assert.Empty(divergences.Except(failures, StringComparer.Ordinal));
    }

    /// <summary>
    /// Programs that each use one rule the fonts of the suite do not depend on, for the glyph of
    /// <see cref="CreateRuleFont"/>: the glyph, the size, the program of the glyph 1, the control value program and the
    /// font program (in hexadecimal), then the advance and the points that FreeType 2.13.3 and 2.15.0 both give (version
    /// 40 interpreter, for black and white pixels), as 26.6 numbers. The font declares two twilight points, one function
    /// and one instruction definition.
    /// </summary>
    public static TheoryData<string, int, int, string, string, string, string> Rules() => new()
    {
        // SVTCA, MDAP[rnd] of 6 points, along each axis.
        { "The rounding mode of the glyph is the grid, after a prep that ends with RDTG", 1, 13, "01b50001020304052f2f2f2f2f2f00b50001020304052f2f2f2f2f2f", "7d", "", "576: 0,0 64,576 320,576 320,320 512,320 512,64 250,69 176,24 175,23" },
        { "The rounding mode of the glyph is the grid, after a prep that ends with ROFF", 1, 13, "01b50001020304052f2f2f2f2f2f00b50001020304052f2f2f2f2f2f", "7a", "", "576: 0,0 64,576 320,576 320,320 512,320 512,64 250,69 176,24 175,23" },
        { "The rounding mode of the glyph is the grid, after a prep that ends with SROUND", 1, 13, "01b50001020304052f2f2f2f2f2f00b50001020304052f2f2f2f2f2f", "b00076", "", "576: 0,0 64,576 320,576 320,320 512,320 512,64 250,69 176,24 175,23" },
        // MIAP of the twilight points 0 and 1; IP of the points 1 to 5, zp0 = 1, zp1 = 0.
        { "IP between a point of the glyph and a twilight point", 1, 13, "01b00013b3010100003e3eb00113b00014b40504030201b00517b00011b0011239", "", "", "576: 31,9 44,593 342,573 343,305 518,292 533,81 250,69 176,24 175,23" },
        // The same, zp0 = 0, zp1 = 1.
        { "IP between a twilight point and a point of the glyph", 1, 13, "01b00013b3010100003e3eb00114b304030201b00417b00011b0051239", "", "", "576: 31,9 44,593 342,573 343,305 518,292 533,81 250,69 176,24 175,23" },
        // MIAP of the twilight points 0 and 1; IP of them; GC and SCFS copy them to the points 3 and 4.
        { "IP of twilight points", 1, 13, "01b00013b3010100003e3eb00113b00015b00011b00512b10001b00217b0052f39b00111b1040146b0011548b00015b1030046b0011548", "", "", "576: 31,9 44,593 342,573 93,305 354,292 512,81 250,69 176,24 175,23" },
        // SCVTCI 0; MIRP[rnd] of the points 1 to 5, along each axis.
        { "MIRP compares the control value with the distance of the scaled points", 1, 12, "01b00010b0001d400a05010401030102010101e4e4e4e4e400400a05010401030102010101e4e4e4e4e4", "", "", "512: 28,8 28,520 348,520 348,264 476,264 476,72 231,64 162,22 161,22" },
        // SCVTCI 60; MIRP[min, rnd] of the points 1 to 5.
        { "MIRP keeps a minimum distance of the scaled points", 1, 7, "01b00010b03c1d400a05010401030102010101ececececec", "", "", "320: 17,5 81,319 209,309 209,164 209,157 273,43 135,37 95,13 94,13" },
        // MIRP[], MIRP[min] and MIRP[rnd] with the control value -1.
        { "MIRP with the control value -1", 1, 13, "01b00010bd0001ffff0002ffff0003ffffe0e8e4", "", "", "576: 31,9 31,593 95,573 31,305 518,292 533,81 250,69 176,24 175,23" },
        // MSIRP of the twilight point 1; its original and current positions are copied to the points 2 and 4.
        { "MSIRP creates a twilight point at the distance", 1, 13, "01b00016b100003eb00010b101643ab00113b00015b1020147b0011548b00015b1040146b0011548", "", "", "576: 31,9 44,593 214,573 343,305 214,292 533,81 250,69 176,24 175,23" },
        // The same, along each axis, with a freedom vector of 45 degrees.
        { "MSIRP creates a twilight point along a diagonal freedom vector", 1, 13, "03b92d412d410bb00016b100003eb00010b101643a01b00015b1020147b0011548b00015b1040146b001154800b00015b1020147b0011548b00015b1040146b0011548", "", "", "576: 31,9 44,593 181,181 343,305 214,214 533,81 250,69 176,24 175,23" },
        // MIAP[] and MIAP[rnd] of the twilight points 0 and 1, whose positions are copied to the points 2 to 4.
        { "MIAP creates a twilight point along the freedom vector", 1, 13, "03b92d412d410bb00016b3010100013e3f01b00015b1020046b0011548b00015b1030047b0011548b00015b1040146b001154800b00015b1020046b0011548b00015b1030047b0011548b00015b1040146b0011548", "", "", "576: 31,9 44,593 375,375 265,265 256,256 533,81 250,69 176,24 175,23" },
        // MIAP of the twilight point 2, copied to the point 2.
        { "The twilight point whose number is the count of maxp", 1, 13, "01b00016b102013eb00015b1020246b0011548", "", "", "576: 31,9 44,593 375,573 343,305 518,292 533,81 250,69 176,24 175,23" },
        // The same with the twilight point 5.
        { "The last twilight point", 1, 13, "01b00016b105013eb00015b1020546b0011548", "", "", "576: 31,9 44,593 375,573 343,305 518,292 533,81 250,69 176,24 175,23" },
        // The font program defines 0x92 as SCFS of the point 1 to 100.
        { "IDEF of the opcode 0x92", 1, 13, "0192", "", "b09289b10164482d", "576: 31,9 100,593 342,573 343,305 518,292 533,81 250,69 176,24 175,23" },
        // The font program defines 0x91 as DUP.
        { "IDEF of the opcode 0x91", 1, 13, "01b10164916048", "", "b09189202d", "576: 31,9 200,593 342,573 343,305 518,292 533,81 250,69 176,24 175,23" },
        // The font program defines the function 5 as MDAP[rnd].
        { "A function whose number is greater than the count of maxp", 1, 13, "01b101052b", "", "b0052c2f2d", "576: 31,9 64,593 342,573 343,305 518,292 533,81 250,69 176,24 175,23" },
        // S45ROUND 0x00; MDAP[rnd] of 6 points.
        { "S45ROUND with a period of half a diagonal", 1, 13, "01b00077b50001020304052f2f2f2f2f2f", "", "", "576: 44,9 66,593 352,573 352,305 528,292 550,81 250,69 176,24 175,23" },
        // S45ROUND 0x61; MDAP[rnd] of 6 points.
        { "S45ROUND with a phase and a threshold", 1, 13, "01b06177b50001020304052f2f2f2f2f2f", "", "", "576: 22,9 22,593 292,573 292,305 472,292 472,81 250,69 176,24 175,23" },
        // ISECT of two pairs of sides.
        { "ISECT of the sides of the glyph", 1, 13, "01b408070603020fb400080702010f", "", "", "576: 1002,529 44,593 342,573 343,305 518,292 533,81 250,69 176,24 343,126" },
        { "ISECT of short sides", 1, 13, "01b401080706070fb403070608070f", "", "", "576: 31,9 194,35 342,573 194,35 518,292 533,81 250,69 176,24 175,23" },
        // Twilight points: the lines from (0, 0) to (8192 px, 0) and from (0, 4096 px) to (8192 px, -4096 px) meet at (4096 px, 0),
        // and SCFS moves the point 1 to 1/256 of it.
        { "ISECT of long lines", 1, 13, "01b00016b001b9400008006348b003b940000800634800b002b9400004006348b003b940000400636548b404000102030f01b001b00446b8400062b0011648", "", "", "576: 31,9 1024,593 342,573 343,305 518,292 533,81 250,69 176,24 175,23" },
        // Freedom vector of 60 degrees; SHPIX of the point 1 by -33.
        { "SHPIX rounds halves away from zero", 1, 13, "01b92001376e0bb001b8ffdf38", "", "", "576: 31,9 27,564 342,573 343,305 518,292 533,81 250,69 176,24 175,23" },
        // SCFS of some points; IUP along each axis.
        { "IUP between points that moved", 1, 13, "01b102032fb1031448b1078248b108c8483100b1075a48b1080a48b9000102bc4830", "", "", "576: 56,-4 69,700 21,679 20,391 195,377 210,151 81,138 130,90 200,10" },
        // SCFS of the points 2 and 3; IUP.
        { "IUP between two points that are scaled to one place", 1, 5, "01b1026448b103c84831", "", "", "256: -20,4 -15,228 100,220 200,117 267,112 273,31 64,27 36,9 35,9" },
        // A composite glyph whose offset is -32, rounded to the grid.
        { "The offset of a component is rounded upward at a half", 2, 125, "", "", "", "5632: 296,88 424,5704 3288,5512 3296,2936 4984,2808 5128,776 2408,664 1688,232 1680,224" },
    };

    [Theory]
    [MemberData(nameof(Rules))]
    public void TheRulesOfTheInstructionsAreThoseOfFreeType(string rule, int glyph, int size, string instructions, string prep, string fpgm, string expected)
    {
        var environment = new PooledFontEnvironment(FontResourceLimits.Default, 64 * 1024 * 1024);
        var face = FontLoader.Load(CreateRuleFont(Convert.FromHexString(instructions), Convert.FromHexString(prep), Convert.FromHexString(fpgm)), environment)[0];
        using var scratch = new GlyphScratch(environment.CreateAllocator("test"));
        using var hinter = TrueTypeHinter.Create(face, size, environment.CreateAllocator("hinter"));
        Assert.NotNull(hinter);
        var budget = new GlyphBudget(FontResourceLimits.Default);
        Assert.True(hinter.TryHint(glyph, scratch, ref budget), rule);
        var actual = new StringBuilder();
        actual.Append(CultureInfo.InvariantCulture, $"{hinter.Advance}:");
        foreach (var point in hinter.Points)
        {
            actual.Append(CultureInfo.InvariantCulture, $" {point.X - hinter.OriginX},{point.Y}");
        }

        Assert.Equal(expected, actual.ToString());
    }

    /// <summary>
    /// Creates a font of 1,000 units per em with a glyph of nine points, whose scaled positions are rarely whole, and a
    /// composite glyph that moves it down by four units.
    /// </summary>
    private static byte[] CreateRuleFont(byte[] instructions, byte[] prep, byte[] fpgm)
    {
        var builder = new FontBuilder { UnitsPerEm = 1000, CmapFormats = FontCmapFormats.Format4 };
        builder.AddGlyph(FontGlyph.Empty(500));
        var glyph = FontGlyph.Polygons(700, [(37, 11), (53, 713), (411, 689), (412, 367), (623, 351), (641, 97), (301, 83), (211, 29), (210, 28)]);
        glyph.Instructions = instructions;
        builder.AddGlyph(glyph, 'A');
        builder.AddGlyph(FontGlyph.Composite(700, new FontComponent { GlyphId = 1, Argument2 = -4, RoundToGrid = true }), 'B');
        var tables = builder.BuildTables();
        tables["prep"] = prep.Length > 0 ? prep : [0xB0, 0, 0x21];
        if (fpgm.Length > 0)
        {
            tables["fpgm"] = fpgm;
        }

        // The control values: 137, 451, -60 and 333 units.
        tables["cvt "] = [0, 137, 1, 195, 255, 196, 1, 77];
        var maxp = tables["maxp"];
        BinaryPrimitives.WriteUInt16BigEndian(maxp.AsSpan(16), 2);
        BinaryPrimitives.WriteUInt16BigEndian(maxp.AsSpan(18), 4);
        BinaryPrimitives.WriteUInt16BigEndian(maxp.AsSpan(20), 1);
        BinaryPrimitives.WriteUInt16BigEndian(maxp.AsSpan(22), 1);
        BinaryPrimitives.WriteUInt16BigEndian(maxp.AsSpan(24), 64);
        return FontBuilder.WriteSfnt(tables);
    }

    private static string Describe(FontFace face) => face.Instance is { } instance ? $"instance {string.Join(' ', instance.UserCoordinates.ToArray().Select(value => value >> 16))}, " : "";

    private static string? Compare(TrueTypeHinter hinter, int advance, int[] contours, int[][] points)
    {
        if (hinter.Advance != advance)
            return $"advance {hinter.Advance}, expected {advance}";

        if (!hinter.Contours.SequenceEqual(contours))
            return "the contours differ";

        var hinted = hinter.Points;
        if (hinted.Length != points.Length)
            return $"{hinted.Length} points, expected {points.Length}";

        for (var i = 0; i < hinted.Length; i++)
        {
            var x = hinted[i].X - hinter.OriginX;
            var onCurve = (hinted[i].Flags & HintPoint.OnCurve) != 0 ? 1 : 0;
            if (x != points[i][0] || hinted[i].Y != points[i][1] || onCurve != points[i][2])
                return $"point {i} is ({x}, {hinted[i].Y}, {onCurve}), expected ({points[i][0]}, {points[i][1]}, {points[i][2]})";
        }

        return null;
    }
}
