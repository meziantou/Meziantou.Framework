using Meziantou.Framework.WebPlatform.Css.Fonts;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Rendering;
using Microsoft.Extensions.Time.Testing;

namespace Meziantou.Framework.WebPlatform.Tests.Css.Layout;

/// <summary>The MathML Core layout (https://w3c.github.io/mathml-core/#presentation-markup) and the OpenType MATH table.</summary>
public sealed class MathLayoutTests : IDisposable
{
    private readonly BrowsingContextScope _contexts = new();
    private readonly FakeTimeProvider _clock = new();

    public void Dispose() => _contexts.Dispose();

    /// <summary>Parses a document whose body has no margin, in a 800x600 viewport; the math elements use the 20px Ahem font unless the markup says otherwise.</summary>
    private Document Parse(string html, string style = "math, math * { font: 20px/1 Ahem }")
    {
        var context = _contexts.Create(new BrowsingContextOptions { TimeProvider = _clock, Viewport = new ViewportOptions { Width = 800, Height = 600 } });
        var document = context.Navigate("https://example.com/", _ => "<!DOCTYPE html><style>body { margin: 0 } " + style + "</style>" + html);
        _contexts.EventLoop.RunUntilIdle();
        return document;
    }

    private static PhysicalRect GetRect(Document document, string id) => document.GetLayoutEngine().GetBorderBoxRect(document.GetElementById(id)!) ?? throw new InvalidOperationException("No box");

    private static OpenTypeFont LoadFace(string path) => FontFile.Load(File.ReadAllBytes(path))!.Faces[0];

    [Theory]
    [InlineData("+", "Infix", "B")]
    [InlineData("(", "Prefix", "F")]
    [InlineData(")", "Postfix", "G")]
    [InlineData("∑", "Prefix", "J")]
    [InlineData("∫", "Prefix", "H")]
    [InlineData("|", "Infix", "ForceDefault")]
    [InlineData("->", "Infix", "Default")]
    [InlineData("≠", "Infix", "Default")]
    [InlineData("+̸", "Infix", "B")]
    [InlineData("→", "Infix", "A")]
    [InlineData("abc", "Infix", "Default")]
    public void OperatorDictionary_Category(string content, string form, string expected)
        => Assert.Equal(Enum.Parse<MathOperatorCategory>(expected), MathOperatorDictionary.GetCategory(content, Enum.Parse<MathOperatorForm>(form)));

    [Fact]
    public void OperatorDictionary_Properties()
    {
        Assert.Equal(MathOperatorFlags.Symmetric | MathOperatorFlags.LargeOp | MathOperatorFlags.MovableLimits, MathOperatorDictionary.GetFlags(MathOperatorCategory.J));
        Assert.Equal(4.0 / 18, MathOperatorDictionary.GetLSpace(MathOperatorCategory.B), 6);
        Assert.True(MathOperatorDictionary.HasInlineStretchAxis(0x2192));
        Assert.False(MathOperatorDictionary.HasInlineStretchAxis('('));
    }

    [Theory]
    [InlineData('A', 0x1D434)]
    [InlineData('h', 0x210E)]
    [InlineData('α', 0x1D6FC)]
    [InlineData('1', '1')]
    public void MathAuto_ItalicMapping(char original, int expected) => Assert.Equal(expected, MathItalicMapping.GetItalic(original));

    [Fact]
    public void MathTable_BundledMathFont()
    {
        var font = BundledFonts.GetFamilyFonts(BundledFonts.MathFamily)[0].Font;
        var math = font.MathTable;
        Assert.NotNull(math);
        Assert.True(math.HasConstants);
        Assert.True(math.GetConstant(MathConstant.AxisHeight) > 0);
        Assert.True(math.DisplayOperatorMinHeight > 0);

        // The parenthesis has size variants and a glyph assembly
        var construction = math.GetConstruction(font.GetGlyphId('('), vertical: true);
        Assert.NotNull(construction);
        Assert.NotEmpty(construction.Variants);
        Assert.Contains(construction.AssemblyParts, part => part.IsExtender);
        Assert.Null(math.GetConstruction(font.GetGlyphId('('), vertical: false));
    }

    [Fact]
    public void MathTable_WptFontConstants()
    {
        var font = LoadFace(TestPaths.External("wpt", "fonts", "math", "fraction-axisheight7000-rulethickness1000.woff"));
        var math = font.MathTable!;
        Assert.Equal(7000, math.GetConstant(MathConstant.AxisHeight));
        Assert.Equal(1000, math.GetConstant(MathConstant.FractionRuleThickness));
    }

    [Fact]
    public void CffGlyphBounds()
    {
        // The glyphs of the fonts of the MathML tests are rectangles drawn with CFF charstrings
        var font = LoadFace(TestPaths.External("wpt", "fonts", "math", "operators.woff"));
        Assert.True(font.HasTable(OpenTypeTag.Cff));
        Assert.True(font.TryGetGlyphBounds(font.GetGlyphId(0x296F), out var bounds));
        Assert.Equal(new GlyphBounds(0, 0, 1000, 1000), bounds);
    }

    [Fact]
    public void GsubSingleSubstitution_Rtlm()
    {
        var font = LoadFace(TestPaths.External("wpt", "fonts", "math", "radical-rtlm.woff"));
        var radical = font.GetGlyphId(0x221A);
        var mirrored = font.GetSingleSubstitution(radical, OpenTypeTag.RightToLeftMirroredForms);
        Assert.NotEqual(radical, mirrored);
        Assert.Equal(radical, font.GetSingleSubstitution(radical, OpenTypeTag.Kern));
    }

    [Fact]
    public void BoxTree_AnonymousMrowAndIgnoredText()
    {
        var document = Parse("<math><msqrt id=s>text<mi>x</mi></msqrt><mrow>text<mi>y</mi></mrow><mspace><mi>z</mi></mspace></math>");
        document.GetLayoutEngine().EnsureLayout();
        var dump = document.GetLayoutEngine().BoxTree!.Dump();
        Assert.Contains("""
                  math <math>
                    block math <msqrt#s>
                      block math anonymous
                        block math <mi>
                          text "x"
                    block math <mrow>
                      block math <mi>
                        text "y"
                    block math <mspace>

            """.ReplaceLineEndings("\n"), dump, StringComparison.Ordinal);
    }

    [Fact]
    public void Mrow_ChildrenAlignedOnTheirBaselines()
    {
        var document = Parse("<math id=m><mspace id=a width=10px height=20px depth=5px></mspace><mspace id=b width=15px height=8px depth=12px></mspace></math>");
        Assert.Equal(new PhysicalRect(0, 0, 25, 32), GetRect(document, "m"));
        Assert.Equal(new PhysicalRect(0, 0, 10, 25), GetRect(document, "a"));
        Assert.Equal(new PhysicalRect(10, 12, 15, 20), GetRect(document, "b"));
    }

    [Fact]
    public void Mrow_OperatorSpacing()
    {
        // + is an infix operator of the category B: 4/18em on each side (rounded to the closest 1/64px)
        var document = Parse("<math><mn id=a>X</mn><mo id=o>+</mo><mn id=b>X</mn></math>");
        var a = GetRect(document, "a");
        var o = GetRect(document, "o");
        var b = GetRect(document, "b");
        Assert.Equal(284.0 / 64, o.X - (a.X + a.Width), 6);
        Assert.Equal(284.0 / 64, b.X - (o.X + o.Width), 6);
    }

    [Fact]
    public void Token_InkExtent()
    {
        // The Ahem glyphs fill the em box (ascent 0.8em, descent 0.2em); the line-height does not change the token
        var document = Parse("<math display=block style='line-height: 5'><mn id=i>X</mn></math>");
        Assert.Equal(20, GetRect(document, "i").Height);
    }

    [Fact]
    public void Token_MathAutoTransform()
    {
        var document = Parse("<div id=d><math><mi>x</mi><mi>xy</mi></math></div>", style: "");
        Assert.Equal("\U0001D465\nxy", ((HtmlElement)document.GetElementById("d")!).InnerText);
    }

    [Fact]
    public void Fraction_NumeratorAboveDenominatorCentered()
    {
        var document = Parse("<math><mfrac id=f><mspace id=n width=10px height=10px></mspace><mspace id=d width=30px height=10px></mspace></mfrac></math>");
        var fraction = GetRect(document, "f");
        var numerator = GetRect(document, "n");
        var denominator = GetRect(document, "d");

        // The UA style sheet adds 1px of inline padding
        Assert.Equal(32, fraction.Width);
        Assert.Equal(11, numerator.X);
        Assert.Equal(1, denominator.X);
        Assert.True(numerator.Y + numerator.Height <= denominator.Y);
    }

    [Fact]
    public void Script_SuperscriptRaised()
    {
        var document = Parse("<math><msup><mspace id=b width=10px height=20px></mspace><mspace id=s width=5px height=5px></mspace></msup></math>");
        var baseRect = GetRect(document, "b");
        var script = GetRect(document, "s");
        Assert.Equal(baseRect.X + baseRect.Width, script.X);
        Assert.True(script.Y + script.Height < baseRect.Y + baseRect.Height);
    }

    [Fact]
    public void Padded_RequestedParameters()
    {
        var document = Parse("<math><mpadded id=p width=50px height=10px depth=5px lspace=3px voffset=2px><mspace id=s width=10px height=10px></mspace></mpadded></math>");
        var padded = GetRect(document, "p");
        Assert.Equal(new PhysicalSize(50, 15), padded.Size);
        Assert.Equal(new PhysicalRect(padded.X + 3, padded.Y - 2, 10, 10), GetRect(document, "s"));
    }

    [Fact]
    public void StretchyOperator_StretchesToTheRow()
    {
        // The parenthesis of the math font (STIX Two Math) is stretched along the block axis with its glyph assembly
        var document = Parse("<math style='font-size: 20px'><mo id=o>(</mo><mspace width=10px height=100px depth=100px></mspace></math>", style: "");
        Assert.True(GetRect(document, "o").Height >= 200);
    }

    [Fact]
    public void SquareRoot_RadicalSymbol()
    {
        var document = Parse("<math style='font-size: 20px'><msqrt id=r><mspace id=s width=10px height=10px></mspace></msqrt></math>", style: "");
        var root = GetRect(document, "r");
        var baseRect = GetRect(document, "s");
        Assert.True(baseRect.X > root.X, "the radical symbol is before the base");
        Assert.True(baseRect.Y > root.Y, "the overbar is above the base");
        var fragment = document.GetLayoutEngine().GetFragments(document.GetElementById("r")!)[0];
        Assert.Equal(2, fragment.MathData!.PaintItems.Count);
    }

    [Fact]
    public void InlineMath_AlignedOnTheBaselineOfTheLine()
    {
        var document = Parse("<div style='font: 20px/1 Ahem'>X<math><mspace id=s width=10px height=30px></mspace></math></div>");
        Assert.Equal(new PhysicalRect(20, 0, 10, 30), GetRect(document, "s"));
    }

    [Fact]
    public void BlockMath_ContentCentered()
    {
        var document = Parse("<math display=block id=m><mspace id=s width=100px height=10px></mspace></math>");
        Assert.Equal(800, GetRect(document, "m").Width);
        Assert.Equal(350, GetRect(document, "s").X);
    }

    [Fact]
    public void Table_WhiteSpaceAroundCommentsDoesNotCreateCells()
    {
        var document = Parse("<table id=t><tr><td style='padding: 0'><div style='width: 10px; height: 10px'></div></td></tr><tr> <!-- c --> <td style='padding: 0'><div style='width: 10px; height: 10px'></div></td></tr></table>", style: "table { border-spacing: 0 }");
        Assert.Equal(10, GetRect(document, "t").Width);
    }

    [Fact]
    public void Table_ColumnSpanAndRowSpanOfTheCells()
    {
        var document = Parse("""
            <math><mtable>
              <mtr><mtd id=a columnspan=2><mspace width=10px height=10px></mspace></mtd><mtd id=b rowspan=2><mspace width=10px height=10px></mspace></mtd></mtr>
              <mtr><mtd id=c><mspace width=30px height=10px></mspace></mtd><mtd id=d><mspace width=30px height=10px></mspace></mtd></mtr>
            </mtable></math>
            """);

        // https://w3c.github.io/mathml-core/#entry-in-table-or-matrix-mtd: the attributes of the HTML cells
        Assert.Equal(GetRect(document, "c").Left, GetRect(document, "a").Left);
        Assert.Equal(GetRect(document, "d").Right, GetRect(document, "a").Right);
        Assert.Equal(GetRect(document, "a").Top, GetRect(document, "b").Top);
        Assert.Equal(GetRect(document, "d").Bottom, GetRect(document, "b").Bottom);

        document.GetElementById("a")!.SetAttribute("columnspan", "1");
        Assert.Equal(GetRect(document, "c").Right, GetRect(document, "a").Right);
    }

    [Fact]
    public void Operator_WithAnElementChildHasTheDefaultProperties()
    {
        // "(" is a prefix operator without spacing; an mo that does not contain only text has the default spacing (5/18em,
        // rounded to the closest 1/64px)
        var plain = GetRect(Parse("<math><mn>1</mn><mo>(</mo><mn id=b>1</mn></math>"), "b").X;
        var withChild = GetRect(Parse("<math><mn>1</mn><mo>(<span></span></mo><mn id=b>1</mn></math>"), "b").X;
        Assert.Equal(plain + (2 * 356.0 / 64), withChild, 6);
    }

    [Fact]
    public void BlockMath_ContentWiderThanTheBoxIsStartAligned()
    {
        var document = Parse("<math display=block id=m style='width: 50px'><mspace id=s width=100px height=10px></mspace></math>");
        Assert.Equal(0, GetRect(document, "s").X);
    }

    private static DisplayItem[] GetItems(Document document, string id)
        => [.. document.GetDisplayList()!.Items.ToArray().Where(item => (item.Source as Element ?? item.Source?.ParentElement)?.Id == id)];

    private static ushort[] GetGlyphs(Document document, string id) => [.. GetItems(document, id).OfType<DrawGlyphsItem>().SelectMany(item => item.Run.Glyphs)];

    private MatchedFont GetArimo()
    {
        var document = Parse("<p id=a style='font-family: Arimo'>a</p>");
        var engine = document.GetLayoutEngine();
        engine.EnsureLayout();
        return engine.BoxTree!.GetPrincipalBox(document.GetElementById("a")!)!.Style.Fonts.PrimaryFont;
    }

    private static MathConstruction? GetConstruction(MatchedFont font, int codePoint, bool vertical) => MathStretchyGlyphs.GetConstruction(font, font.GetGlyph(codePoint), codePoint, vertical);

    [Fact]
    public void FontFeatures_ScriptStyleAlternates()
    {
        // The prime has script style alternates in the bundled font
        var document = Parse("<math><msup><mi>f</mi><mo id=script>′</mo></msup><mo id=normal>′</mo><mo id=off style='math-depth: 1; font-feature-settings: \"ssty\" 0'>′</mo></math>", style: "");
        var normal = GetGlyphs(document, "normal");
        Assert.NotEqual(normal, GetGlyphs(document, "script"));
        Assert.Equal(normal, GetGlyphs(document, "off"));
    }

    [Fact]
    public void FontFeatures_DotlessBaseOfAnAccent()
    {
        var document = Parse("<math><mover accent=true id=m><mi id=accented>i</mi><mo>^</mo></mover><mover><mi id=plain>i</mi><mo>^</mo></mover></math>", style: "");
        var plain = GetGlyphs(document, "plain");
        var accented = GetGlyphs(document, "accented");
        Assert.NotEqual(plain, accented);
        var font = BundledFonts.GetFamilyFonts(BundledFonts.MathFamily)[0].Font;
        Assert.Equal([font.GetMathSubstitution(plain[0], OpenTypeTag.DotlessForms)], accented);

        document.GetElementById("m")!.RemoveAttribute("accent");
        Assert.Equal(plain, GetGlyphs(document, "accented"));
    }

    [Fact]
    public void FontFeatures_FlattenedAccentOverATallBase()
    {
        var font = BundledFonts.GetFamilyFonts(BundledFonts.MathFamily)[0].Font;
        var circumflex = font.GetGlyphId(0x302);
        var flattened = font.GetMathSubstitution(circumflex, OpenTypeTag.FlattenedAccentForms);
        Assert.NotEqual(circumflex, flattened);

        var document = Parse("<math><mover accent=true><mi>a</mi><mo id=low stretchy=false>&#x302;</mo></mover><mover accent=true><mspace height=40px width=10px></mspace><mo id=tall stretchy=false>&#x302;</mo></mover></math>", style: "");
        Assert.Equal([circumflex], GetGlyphs(document, "low"));
        Assert.Equal([flattened], GetGlyphs(document, "tall"));
    }

    [Theory]
    [InlineData('|', true, true)]
    [InlineData('|', false, false)]
    [InlineData('_', false, true)]
    [InlineData('x', true, false)]
    public void UnicodeAssembly_FontWithoutMathVariants(char character, bool vertical, bool expected)
    {
        var construction = GetConstruction(GetArimo(), character, vertical);
        Assert.Equal(expected, construction is not null);
        if (construction is not null)
        {
            Assert.Contains(construction.Parts, part => part.IsExtender);
            Assert.Equal(0, construction.MinConnectorOverlap);
        }
    }

    [Fact]
    public void UnicodeAssembly_StretchesTheOperator()
    {
        var document = Parse("<math><mspace height=100px width=1px></mspace><mo id=o stretchy=true symmetric=false>|</mo></math>", style: "math { font: 20px Arimo }");
        Assert.InRange(GetRect(document, "o").Height, 100, 130);
        Assert.True(GetGlyphs(document, "o").Length > 2);
    }

    [Fact]
    public void UnicodeAssembly_TheNumberOfRepetitionsIsLimited()
    {
        var font = GetArimo();
        var shaped = MathStretchyGlyphs.Shape(font, 20, font.GetGlyph('|'), '|', vertical: true, 1e12)!;
        Assert.InRange(shaped.Glyphs.Length, 2, 10_000);
    }

    [Fact]
    public void GlyphAssembly_PositionsOfTheGlyphs()
    {
        // The parts are 10, 5, 5... and 20 font units long and overlap by 1 unit
        var font = GetArimo();
        var glyph = font.GetGlyph('|');
        var other = font.GetGlyph('_');
        MathAssemblyPart[] parts = [new(glyph, 0, 1, 10, IsExtender: false), new(other, 1, 1, 5, IsExtender: true), new(glyph, 1, 0, 20, IsExtender: false)];
        var shaped = MathStretchyGlyphs.ShapeAssembly(font, 20, new MathConstruction([], parts, 0, 1), 60, vertical: false);
        var glyphs = new List<MathPlacedGlyph>();
        foreach (var placed in shaped.Glyphs)
        {
            glyphs.Add(placed);
        }

        Assert.Equal(shaped.Glyphs.Length, glyphs.Count);
        Assert.True(glyphs.Count > 5);
        Assert.Equal(glyph, glyphs[0].Glyph);
        Assert.Equal(glyph, glyphs[^1].Glyph);
        Assert.Equal(0, glyphs[0].X);
        Assert.All(glyphs, placed => Assert.Equal(0, placed.Y));
        for (var i = 1; i < glyphs.Count - 1; i++)
        {
            Assert.Equal(other, glyphs[i].Glyph);
            Assert.True(glyphs[i].X > glyphs[i - 1].X);
            Assert.True(i < 3 || Math.Abs((glyphs[i].X - glyphs[i - 1].X) - (glyphs[2].X - glyphs[1].X)) < 1e-9);
        }

        Assert.Equal(shaped.Width, glyphs[^1].X + (20 * 20d / font.Font.UnitsPerEm), 6);
    }

    [Fact]
    public void GlyphAssembly_TheRepetitionsOfAnExtenderAreStoredOnce()
    {
        var font = GetArimo();
        var glyph = font.GetGlyph('|');
        MathStretchyGlyphs.Shape(font, 20, glyph, '|', vertical: true, 100);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var shaped = MathStretchyGlyphs.Shape(font, 20, glyph, '|', vertical: true, 100_000)!;
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(shaped.Glyphs.Length > 1000);
        Assert.True(allocated < 4096, $"Allocated {allocated} bytes for {shaped.Glyphs.Length} glyphs");
    }

    [Fact]
    public void GlyphAssembly_TheNumberOfGlyphsIsLimitedWhenTheAssemblyHasManyExtenders()
    {
        // An assembly of 1,000 tiny extenders, each repeated to reach a huge size
        var font = GetArimo();
        var glyph = font.GetGlyph('|');
        var parts = new MathAssemblyPart[1002];
        parts[0] = new MathAssemblyPart(glyph, 0, 1, 10, IsExtender: false);
        parts[^1] = new MathAssemblyPart(glyph, 1, 0, 10, IsExtender: false);
        for (var i = 1; i < parts.Length - 1; i++)
        {
            parts[i] = new MathAssemblyPart(glyph, 1, 1, 2, IsExtender: true);
        }

        var shaped = MathStretchyGlyphs.ShapeAssembly(font, 20, new MathConstruction([], parts, 0, 1), 1e9, vertical: true);
        Assert.InRange(shaped.Glyphs.Length, parts.Length, MathStretchyGlyphs.MaxAssemblyGlyphs);
        Assert.True(shaped.Ascent > 0);
    }

    [Fact]
    public void LargeOperator_IntrinsicSizesUseTheItalicCorrectionOfTheDisplayGlyph()
    {
        // The subscript of a large operator is moved by the italic correction of the glyph of its display size
        var document = Parse("<div style='float: left' id=f><math displaystyle=true><msub><mo id=o stretchy=false lspace=0 rspace=0>∫</mo><mspace width=50px height=5px></mspace></msub></math></div>", style: "");
        var width = GetRect(document, "f").Width;
        var parameters = MathFontParameters.Get(document.GetLayoutEngine().BoxTree!.GetPrincipalBox(document.GetElementById("o")!)!.Style);
        var glyph = parameters.Font.GetGlyph('∫');
        var display = MathStretchyGlyphs.Shape(parameters.Font, parameters.EmSize, glyph, '∫', vertical: true, parameters.DisplayOperatorMinHeight)!;
        Assert.True(display.ItalicCorrection > 0);
        Assert.NotEqual(MathStretchyGlyphs.ShapeGlyph(parameters.Font, parameters.EmSize, glyph).ItalicCorrection, display.ItalicCorrection);
        Assert.Equal(MathStretchyGlyphs.GetPreferredInlineSize(parameters.Font, parameters.EmSize, glyph, '∫') + 50 - display.ItalicCorrection + parameters.SpaceAfterScript, width, 1);
    }

    [Theory]
    [InlineData("ltr", false)]
    [InlineData("rtl", true)]
    public void SquareRoot_MirroredInRightToLeftMathWithoutRtlmGlyph(string direction, bool isMirrored)
    {
        var document = Parse("<math dir=" + direction + "><msqrt id=s><mspace width=20px height=20px></mspace></msqrt></math>", style: "");
        var items = document.GetDisplayList()!.Items.ToArray();
        var glyph = Array.FindIndex(items, item => item is DrawGlyphsItem && item.Source == document.GetElementById("s"));
        Assert.True(glyph > 0);
        var rect = GetRect(document, "s");
        Assert.Equal(isMirrored, items[glyph - 1] is TransformItem { Matrix: { A: -1, D: 1 } matrix } && matrix.E / 2 > rect.Left + (rect.Width / 2));
    }

    [Theory]
    [InlineData("mi")]
    [InlineData("mn")]
    [InlineData("mo")]
    [InlineData("ms")]
    [InlineData("mtext")]
    [InlineData("mrow")]
    [InlineData("mstyle")]
    [InlineData("msqrt")]
    [InlineData("mpadded")]
    [InlineData("mfrac")]
    [InlineData("mtd")]
    public void AbsolutelyPositionedChild_HasOneFragment(string name)
    {
        foreach (var content in new[] { "", "X", "<div>X</div>" })
        {
            var document = Parse($"<math><{name} id=parent>{content}<div id=a style='position: absolute; width: 7px; height: 5px'></div></{name}></math>");
            var element = document.GetElementById("a")!;
            Assert.Equal(1u, element.GetClientRects().Length);
            Assert.Equal((7d, 5d), (GetRect(document, "a").Width, GetRect(document, "a").Height));

            // It stays the only one when its contents change
            element.AppendChild(document.CreateElement("br"));
            Assert.Equal(1u, element.GetClientRects().Length);
        }
    }

    [Fact]
    public void AbsolutelyPositionedChild_OfATokenElement_IsAtItsStaticPosition()
    {
        // The static position in the contents of the token element: after the block, in the line
        var document = Parse("""
            <math><mtext><div style="width: 30px; height: 20px"></div><div id=a style="position: absolute">X</div></mtext></math>
            <math><mtext id=t>XX<span id=b style="position: absolute">X</span></mtext></math>
            """);
        Assert.Equal(20, GetRect(document, "a").Top);
        Assert.Equal(GetRect(document, "t").Left + 40, GetRect(document, "b").Left);
    }

    [Fact]
    public void AbsolutelyPositionedChild_OfATokenElement_ContentsChanged()
    {
        var document = Parse("<math><mtext><div style='position: absolute'><span><span style='display: table-caption'>a<b id=m style='display: inline-block'>m</b></span>lorem ipsum<br id=br> </span></div></mtext></math>");
        var element = document.GetElementById("m")!;
        Assert.Equal(1u, element.GetClientRects().Length);
        document.GetElementById("br")!.After(document.CreateElement("i"));
        Assert.Equal(1u, element.GetClientRects().Length);
    }

    [Fact]
    public void AbsolutelyPositionedChild_NestedTokenElements_AreLaidOutOnce()
    {
        Assert.InRange(Count(100), 100, 2 * Count(50));

        long Count(int depth)
        {
            var document = Parse(string.Concat(Enumerable.Repeat("<math><mtext><div style='position: absolute'>", depth)) + "<b id=x style='display: inline-block'>x</b>");
            var engine = document.GetLayoutEngine();
            Assert.Equal(1u, document.GetElementById("x")!.GetClientRects().Length);
            return engine.BoxLayoutCount;
        }
    }

    // The children of a row, the operands of the scripts and the cells are laid out again once their target size is known: with
    // twice the layouts at each level, 12 more levels would multiply the allocations by 4096. The printed documents and the ones with
    // scroll markers do not keep the layouts of a pass for the next ones
    [Theory]
    [InlineData("screen", "<mfrac><mo>(</mo><mrow>")]
    [InlineData("print", "<mfrac><mo>(</mo><mrow>")]
    [InlineData("scroll-markers", "<mfrac><mo>(</mo><mrow>")]
    [InlineData("screen", "<msub><mo>(</mo><mrow>")]
    [InlineData("print", "<msub><mo>(</mo><mrow>")]
    [InlineData("print", "<msup><mo>(</mo><mrow>")]
    [InlineData("print", "<munder><mo>(</mo><mrow>")]
    [InlineData("print", "<mmultiscripts><mo>(</mo><mrow>")]
    [InlineData("print", "<mrow><mo>(</mo><mrow>")]
    [InlineData("screen", "<mtable><mtr><mtd style='padding: 0'>")]
    [InlineData("print", "<mtable><mtr><mtd style='padding: 0'>")]
    [InlineData("print", "<mtable><mtr><mtd><mo>(</mo></mtd><mtd>")]
    public void NestedElements_AreLaidOutInPolynomialTime(string mode, string level)
    {
        Measure(4);
        var allocated = Measure(12);
        var allocatedDeeper = Measure(24);
        Assert.True(allocatedDeeper < allocated * 24, $"Allocated {allocated} bytes for 12 levels and {allocatedDeeper} bytes for 24 levels");

        // (work that allocates nothing must not be exponential either: this layout would not end)
        Measure(40);

        long Measure(int depth)
        {
            var html = "<!DOCTYPE html><math><mrow>" + string.Concat(Enumerable.Repeat(level, depth)) + "<mi>x</mi>";
            var document = Parse(mode == "scroll-markers" ? "<style>#s { overflow: auto; height: 10px; scroll-marker-group: after } #s div::scroll-marker { content: '' }</style><div id=s><div>x</div></div>" + html : html);
            document.GetStyleEngine();
            var before = GC.GetAllocatedBytesForCurrentThread();
            if (mode == "print")
            {
                using var session = document.BeginPrint(new PrintOptions());
                Assert.Single(session.GetPages());
            }
            else
            {
                document.GetLayoutEngine().EnsureLayout();
            }

            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }

    [Fact]
    public void StackingContext_OfTheOutermostElement()
    {
        // The z-index of a descendant does not escape the math element
        var document = Parse("<math id=m><mi id=i style='position: relative; z-index: 10'>X</mi></math><div style='position: absolute; top: 0; left: 0; width: 100px; height: 100px' id=d></div>");
        var engine = document.GetLayoutEngine();
        engine.EnsureLayout();
        Assert.True(StackingContexts.EstablishesStackingContext(engine.BoxTree!.GetPrincipalBox(document.GetElementById("m")!)!));
        Assert.Equal("d", document.ElementFromPoint(5, 5)!.Id);
    }

    [Fact]
    public void StackingContext_GraphicalItemsPaintedAfterTheTexts()
    {
        var document = Parse("<math><mfrac id=f><mn id=n>1</mn><mn id=d>2</mn></mfrac></math>");
        var items = document.GetDisplayList()!.Items.ToArray();
        var bar = Array.FindIndex(items, item => item is DrawRectItem && item.Source == document.GetElementById("f"));
        var lastText = Array.FindLastIndex(items, item => item is DrawGlyphsItem);
        Assert.True(bar > lastText);
        Assert.True(lastText > 0);
    }

    [Fact]
    public void Table_ColumnAlign()
    {
        var document = Parse("""
            <math><mtable id=t columnalign="left right">
              <mtr><mtd><mspace width=100px></mspace></mtd><mtd><mspace width=100px></mspace></mtd><mtd><mspace width=100px></mspace></mtd></mtr>
              <mtr><mtd><mspace id=a width=10px></mspace></mtd><mtd><mspace id=b width=10px></mspace></mtd><mtd columnalign=center><mspace id=c width=10px></mspace></mtd></mtr>
              <mtr columnalign=right><mtd><mspace id=d width=10px></mspace></mtd><mtd rowspan=2></mtd><mtd></mtd></mtr>
              <mtr><mtd></mtd><mtd><mspace id=e width=10px></mspace></mtd></mtr>
            </mtable></math>
            """, style: "mtd { padding: 0 !important }");
        Assert.Equal(0, GetRect(document, "a").X, 3);
        Assert.Equal(190, GetRect(document, "b").X, 3);
        Assert.Equal(245, GetRect(document, "c").X, 3);
        Assert.Equal(90, GetRect(document, "d").X, 3);

        // The second cell of the last row is in the third column: the last value of the list is repeated
        Assert.Equal(290, GetRect(document, "e").X, 3);

        document.GetElementById("t")!.SetAttribute("columnalign", "center");
        Assert.Equal(45, GetRect(document, "a").X, 3);
    }

    [Fact]
    public void Table_ColumnAlignIsPhysicalInRightToLeftMath()
    {
        var document = Parse("<math dir=rtl><mtable id=t columnalign=left><mtr><mtd><mspace width=100px></mspace></mtd></mtr><mtr><mtd><mspace id=a width=10px></mspace></mtd></mtr></mtable></math>", style: "mtd { padding: 0 !important }");
        Assert.Equal(GetRect(document, "t").Left, GetRect(document, "a").Left, 3);
    }

    [Theory]
    [InlineData("top", 0)]
    [InlineData("bottom", 90)]
    [InlineData("center", 45)]
    public void Table_RowAlign(string value, double expected)
    {
        var document = Parse("<math><mtable id=t rowalign='top " + value + "'><mtr><mtd><mspace height=10px></mspace></mtd></mtr><mtr id=r><mtd rowalign=baseline><mspace height=100px></mspace></mtd><mtd><mspace id=a height=10px></mspace></mtd><mtd style='vertical-align: bottom'><mspace id=b height=10px></mspace></mtd></mtr></mtable></math>", style: "mtd { padding: 0 !important }");
        var top = GetRect(document, "r").Top;
        Assert.Equal(expected, GetRect(document, "a").Top - top, 3);
        Assert.Equal(90, GetRect(document, "b").Top - top, 3);
    }

    [Theory]
    [InlineData("top", 0)]
    [InlineData("bottom", 100)]
    [InlineData("center", 50)]
    [InlineData("baseline", 50)]
    [InlineData("top 2", 20)]
    [InlineData("bottom 1", 20)]
    [InlineData("top -1", 20)]
    [InlineData("top 5", 0)]
    public void Table_Align(string value, double expected)
    {
        var document = Parse("<math><mspace id=s height=10px depth=0px></mspace><mtable id=t align='" + value + "'><mtr><mtd><mspace height=20px></mspace></mtd></mtr><mtr><mtd><mspace height=80px></mspace></mtd></mtr></mtable></math>", style: "mtd { padding: 0 !important }");
        Assert.Equal(expected, GetRect(document, "s").Bottom - GetRect(document, "t").Top, 3);
    }

    [Theory]
    [InlineData("box", 4, 0)]
    [InlineData("left right", 2, 0)]
    [InlineData("actuarial", 2, 0)]
    [InlineData("madruwb", 2, 0)]
    [InlineData("verticalstrike horizontalstrike", 2, 0)]
    [InlineData("longdiv", 1, 1)]
    [InlineData("phasorangle", 1, 1)]
    [InlineData("roundedbox", 0, 1)]
    [InlineData("circle", 0, 1)]
    [InlineData("updiagonalstrike downdiagonalstrike", 0, 2)]
    [InlineData("northeastarrow northeastarrow", 0, 1)]
    [InlineData("leftrightarrow", 0, 1)]
    [InlineData("", 0, 0)]
    [InlineData("radical unknown", 0, 0)]
    public void Enclose_Notations(string notation, int rules, int paths)
    {
        var document = Parse("<math><menclose id=e notation='" + notation + "'><mspace id=s width=40px height=20px></mspace></menclose></math>", style: "");
        Assert.Equal(rules, GetItems(document, "e").OfType<DrawRectItem>().Count());
        Assert.Equal(paths, GetItems(document, "e").OfType<DrawPathItem>().Count());

        var outer = GetRect(document, "e");
        var inner = GetRect(document, "s");
        Assert.True(outer.Left <= inner.Left && outer.Top <= inner.Top && outer.Right >= inner.Right && outer.Bottom >= inner.Bottom);
    }

    [Fact]
    public void Enclose_DefaultNotationAndSides()
    {
        var document = Parse("<math><menclose id=e><mspace id=s width=40px height=20px></mspace></menclose></math>", style: "");
        Assert.Single(GetItems(document, "e").OfType<DrawPathItem>());
        Assert.True(GetRect(document, "s").Left > GetRect(document, "e").Left);
        Assert.Equal(GetRect(document, "e").Right, GetRect(document, "s").Right, 3);

        // The symbol is at the inline-start side, the sides are physical
        document = Parse("<math dir=rtl><menclose id=e><mspace id=s width=40px height=20px></mspace></menclose></math>", style: "");
        Assert.Equal(GetRect(document, "e").Left, GetRect(document, "s").Left, 3);
        document = Parse("<math dir=rtl><menclose id=e notation=left><mspace id=s width=40px height=20px></mspace></menclose></math>", style: "");
        Assert.Equal(GetRect(document, "e").Right, GetRect(document, "s").Right, 3);
        Assert.Equal(GetRect(document, "e").Left, GetItems(document, "e").OfType<DrawRectItem>().Single().Rect.X, 3);
    }

    [Fact]
    public void LineBreaking_IsOptIn()
    {
        const string Content = "<mn id=a>XXX</mn><mo id=o>+</mo><mn id=b>XXX</mn>";
        var document = Parse("<div style='width: 100px'><math display=block>" + Content + "</math></div>");
        Assert.Equal(GetRect(document, "a").Top, GetRect(document, "b").Top, 3);

        document = Parse("<div style='width: 100px'><math display=block overflow=linebreak><mrow>" + Content + "</mrow></math></div>");
        Assert.True(GetRect(document, "b").Top >= GetRect(document, "a").Bottom);

        // The operator starts the line, without the space before it
        Assert.Equal(GetRect(document, "a").Left, GetRect(document, "o").Left, 3);
        Assert.True(GetRect(document, "b").Right <= 100);
    }

    [Theory]
    [InlineData("<mo id=o linebreakstyle=after>+</mo>", true)]
    [InlineData("<mo id=o>,</mo>", true)]
    [InlineData("<mo id=o>+</mo>", false)]
    public void LineBreaking_Style(string op, bool isAfter)
    {
        var document = Parse("<div style='width: 100px'><math display=block overflow=linebreak><mspace id=a width=50px height=10px></mspace>" + op + "<mspace id=b width=50px height=10px></mspace></math></div>");
        Assert.True(GetRect(document, "b").Top > GetRect(document, "a").Top);
        Assert.Equal(isAfter, GetRect(document, "o").Left > GetRect(document, "a").Left);
    }

    [Fact]
    public void LineBreaking_Example()
    {
        #region WebPlatform_MathLineBreaking
        using var context = new BrowsingContext();
        var document = context.Navigate("https://example.com/", _ => """
            <!DOCTYPE html>
            <div style="width: 100px">
              <math display="block" overflow="linebreak">
                <mtext>first term</mtext><mo>+</mo><mtext id="second">second term</mtext>
              </math>
            </div>
            """);

        // The formula is too wide: the operator and the second term are on the next line
        var first = document.QuerySelector("mtext")!.GetBoundingClientRect();
        var second = document.GetElementById("second")!.GetBoundingClientRect();
        Assert.True(second.Top >= first.Bottom);
        #endregion
    }

    [Fact]
    public void LineBreaking_NoBreak()
    {
        var document = Parse("<div style='width: 100px'><math display=block overflow=linebreak><mn id=a>XXX</mn><mo linebreak=nobreak>+</mo><mn id=b>XXX</mn></math></div>");
        Assert.Equal(GetRect(document, "a").Top, GetRect(document, "b").Top, 3);
    }

    [Theory]
    [InlineData("<mspace linebreak=newline></mspace>")]
    [InlineData("<mo linebreak=newline>+</mo>")]
    public void LineBreaking_Forced(string separator)
    {
        var document = Parse("<math id=m><mspace id=a width=60px height=10px></mspace>" + separator + "<mspace id=b width=10px height=10px></mspace></math>");
        Assert.True(GetRect(document, "b").Top >= GetRect(document, "a").Bottom);
        Assert.InRange(GetRect(document, "m").Width, 60, 69);
    }

    [Fact]
    public void LineBreaking_ManyLines()
    {
        var content = string.Concat(Enumerable.Range(0, 8).Select(i => "<mn id=s" + i + ">XX</mn><mo>+</mo>"));
        var document = Parse("<div style='width: 60px'><math display=block overflow=linebreak id=m>" + content + "</math></div>");
        for (var i = 1; i < 8; i++)
        {
            Assert.True(GetRect(document, "s" + i).Top >= GetRect(document, "s" + (i - 1)).Bottom);
        }

        Assert.True(GetRect(document, "m").Bottom >= GetRect(document, "s7").Bottom);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(MathFormattingContext.MaxNestedInlineStretchDepth, true)]
    [InlineData(MathFormattingContext.MaxNestedInlineStretchDepth + 1, false)] // The innermost munder is laid out once, with the constraint 0
    public void Stretching_NestedInlineStretchyScripts(int depth, bool stretched)
    {
        var document = Parse(GetNestedInlineStretchyScripts(depth), style: "");
        Assert.Equal(stretched, GetRect(document, "arrow").Width >= 99);
    }

    [Fact(Timeout = 60_000)]
    public async Task Stretching_DeeplyNestedInlineStretchyScripts()
    {
        await Task.Yield();

        // Each munder whose children all stretch lays them out twice: the ones nested too deeply lay them out once
        var document = Parse(GetNestedInlineStretchyScripts(40), style: "");
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        Assert.True(GetRect(document, "arrow").Width < 99);
    }

    [Fact(DisableParallelization = true)]
    public void EmbellishedOperator_NestedRows()
    {
        // The rows around the operator are an embellished operator: the outermost one has the spacing of an infix operator
        static string GetMarkup(int depth)
            => "<math><mn id=a>1</mn>" + string.Concat(Enumerable.Repeat("<mrow><mspace></mspace>", depth)) + "<mo>+</mo>"
                + string.Concat(Enumerable.Repeat("</mrow>", depth)) + "<mn id=b>2</mn></math>";

        var expected = GetRect(Parse(GetMarkup(1)), "b").Left;
        Assert.True(expected > 40);
        Assert.Equal(expected, GetRect(Parse(GetMarkup(50)), "b").Left);

        // The core operator, the space-like status and the outermost embellished operator of each row are found once in the
        // layout pass: the rows are not walked again for each of their ancestors
        var document = Parse(GetMarkup(2000));
        var rect = CpuTimeBudget.Run("Laying out deeply nested embellished operators", TimeSpan.FromSeconds(2), () => GetRect(document, "b"));
        Assert.Equal(expected, rect.Left);
    }

    [Theory]
    [InlineData("<mo id=leaf>+</mo>", true, false)]
    [InlineData("<mspace id=leaf></mspace>", false, true)]
    public void EmbellishedOperator_DeeplyNestedRows(string leaf, bool isEmbellishedOperator, bool isSpaceLike)
    {
        // The nested rows are walked without recursion, on a thread with a small stack
        Exception? exception = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var contexts = new BrowsingContextScope();
                var context = contexts.Create(new BrowsingContextOptions { Viewport = new ViewportOptions { Width = 800, Height = 600 } });
                var document = context.Navigate("https://example.com/", _ => "<!DOCTYPE html><math><mrow id=row>" + string.Concat(Enumerable.Repeat("<mrow>", 30_000)) + leaf + "</math>");
                var tree = BoxTree.Build(document);
                var row = tree.GetPrincipalBox(document.GetElementById("row")!)!;
                Assert.Same(isEmbellishedOperator ? tree.GetPrincipalBox(document.GetElementById("leaf")!) : null, MathLayoutBoxes.GetCoreOperator(row));
                Assert.Equal(isSpaceLike, MathLayoutBoxes.IsSpaceLike(row));
            }
#pragma warning disable CA1031 // The exception is rethrown by the test thread
            catch (Exception ex)
#pragma warning restore CA1031
            {
                exception = ex;
            }
        }, 1024 * 1024);
        thread.Start();
        thread.Join();
        Assert.Null(exception);
    }

    /// <summary>
    /// Returns munder elements whose children are a stretchy arrow and the next munder, nested <paramref name="depth"/> times; the
    /// innermost one has the arrow <c>arrow</c>, stretched to the 100px of its mspace when its parent stretches its children.
    /// </summary>
    private static string GetNestedInlineStretchyScripts(int depth)
        => "<math>" + string.Concat(Enumerable.Repeat("<munder><mo>&#x2192;</mo>", depth))
            + "<munder><mo id=arrow>&#x2192;</mo><mspace width=100px height=10px></mspace></munder>"
            + string.Concat(Enumerable.Repeat("</munder>", depth)) + "</math>";
}
