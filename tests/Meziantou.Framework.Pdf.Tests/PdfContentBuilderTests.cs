using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using Meziantou.Framework.Fonts;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Tests;

public sealed class PdfContentBuilderTests
{
    [Fact]
    public void Operators()
    {
        var (page, builder) = Create();
        builder
            .SaveGraphicsState()
            .Transform(new PdfMatrix(1, 0, 0, 1, 10.5, -3))
            .SetLineWidth(2)
            .SetLineCap(PdfLineCap.Round)
            .SetLineJoin(PdfLineJoin.Bevel)
            .SetMiterLimit(4)
            .SetDashPattern([3, 2], 1)
            .SetFlatness(1)
            .SetRenderingIntent("Perceptual")
            .MoveTo(0, 0)
            .LineTo(10, 0)
            .CurveTo(1, 2, 3, 4, 5, 6)
            .CurveToFromCurrentPoint(1, 2, 3, 4)
            .CurveToEndPoint(1, 2, 3, 4)
            .ClosePath()
            .Rectangle(1, 2, 3, 4)
            .Clip(PdfFillRule.EvenOdd)
            .EndPath()
            .SetStrokeCmyk(0, 0.5, 1, 0)
            .SetFillGray(0.25)
            .SetFillColorSpace("DeviceRGB")
            .SetFillColorComponents(1, 0, 0)
            .Rectangle(0, 0, 1, 1)
            .FillAndStroke(PdfFillRule.EvenOdd)
            .RestoreGraphicsState();

        Assert.Equal(
            """
            q
            1 0 0 1 10.5 -3 cm
            2 w
            1 J
            2 j
            4 M
            [3 2] 1 d
            1 i
            /Perceptual ri
            0 0 m
            10 0 l
            1 2 3 4 5 6 c
            1 2 3 4 v
            1 2 3 4 y
            h
            1 2 3 4 re
            W*
            n
            0 0.5 1 0 K
            0.25 g
            /DeviceRGB cs
            1 0 0 scn
            0 0 1 1 re
            B*
            Q

            """.Replace("\r\n", "\n", StringComparison.Ordinal),
            Encoding.ASCII.GetString(page.GetContentData()));
    }

    [Fact]
    public void TextOperators()
    {
        var (page, builder) = Create();
        builder
            .BeginText()
            .SetFont(PdfFont.GetStandardFont(PdfStandardFont.Courier), 12)
            .SetCharacterSpacing(1)
            .SetWordSpacing(2)
            .SetHorizontalScaling(90)
            .SetTextLeading(14)
            .SetTextRenderingMode(PdfTextRenderingMode.Invisible)
            .SetTextRise(3)
            .MoveTextPosition(10, 20)
            .MoveTextPositionAndSetLeading(0, -14)
            .SetTextMatrix(new PdfMatrix(1, 0, 0, 1, 5, 5))
            .MoveToNextLine()
            .ShowText("a(b)")
            .ShowTextOnNextLine("c")
            .ShowText(["A", -120, "V"])
            .EndText();

        Assert.Equal(
            """
            BT
            /F1 12 Tf
            1 Tc
            2 Tw
            90 Tz
            14 TL
            3 Tr
            3 Ts
            10 20 Td
            0 -14 TD
            1 0 0 1 5 5 Tm
            T*
            (a\(b\)) Tj
            (c) '
            [(A) -120 (V)] TJ
            ET

            """.Replace("\r\n", "\n", StringComparison.Ordinal),
            Encoding.ASCII.GetString(page.GetContentData()));
        Assert.Equal("Courier", page.Resources!.Get<PdfDictionary>(PdfName.Create("Font"))!.Get<PdfDictionary>(PdfName.Create("F1"))!.GetName(PdfName.Create("BaseFont"))!.Value);
    }

    [Fact]
    public void MarkedContent()
    {
        var (page, builder) = Create();
        builder
            .BeginMarkedContent("Artifact")
            .EndMarkedContent()
            .BeginMarkedContent("Span", new PdfDictionary { [PdfName.Create("MCID")] = PdfInteger.Get(0) })
            .MarkPoint("Point")
            .MarkPoint("Point", new PdfDictionary { [PdfName.Create("A")] = PdfBoolean.True })
            .EndMarkedContent()
            .AppendRawContent("% raw"u8);

        Assert.Equal("/Artifact BMC\nEMC\n/Span <</MCID 0>> BDC\n/Point MP\n/Point <</A true>> DP\nEMC\n% raw\n", Encoding.ASCII.GetString(page.GetContentData()));
    }

    [Fact]
    public void FontsAreSharedAndNamedOnce()
    {
        var (page, builder) = Create();
        var helvetica = PdfFont.GetStandardFont(PdfStandardFont.Helvetica);
        builder.DrawText("a", helvetica, 10, 0, 0).DrawText("b", PdfFont.GetStandardFont(PdfStandardFont.Courier), 10, 0, 0).DrawText("c", helvetica, 10, 0, 0);

        var fonts = page.Resources!.Get<PdfDictionary>(PdfName.Create("Font"))!;
        Assert.Equal(["F1", "F2"], fonts.Keys.Select(k => k.Value));
        Assert.Contains("/F1 10 Tf\n0 0 Td\n(c)", Encoding.ASCII.GetString(page.GetContentData()), StringComparison.Ordinal);
    }

    [Fact]
    public void StructureIsChecked()
    {
        var (_, builder) = Create();

        Assert.Throws<InvalidOperationException>(() => builder.RestoreGraphicsState());
        Assert.Throws<InvalidOperationException>(() => builder.EndText());
        Assert.Throws<InvalidOperationException>(() => builder.EndMarkedContent());
        Assert.Throws<InvalidOperationException>(() => builder.ShowText("x"));
        builder.BeginText();
        Assert.Throws<InvalidOperationException>(() => builder.BeginText());
        Assert.Throws<InvalidOperationException>(() => builder.ShowText("no font"));
        Assert.Throws<InvalidOperationException>(() => builder.MoveTo(0, 0));
        Assert.Throws<InvalidOperationException>(() => builder.SaveGraphicsState());
        builder.EndText();
        Assert.Throws<ArgumentOutOfRangeException>(() => builder.SetLineWidth(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => PdfColor.FromRgb(2, 0, 0));
    }

    [Fact]
    public void FontIsPartOfTheGraphicsState()
    {
        var (_, builder) = Create();
        builder.SaveGraphicsState().BeginText().SetFont(PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 10).EndText().RestoreGraphicsState().BeginText();

        Assert.Throws<InvalidOperationException>(() => builder.ShowText("x"));
    }

    [Fact]
    public void DrawTextWithACharacterTheFontDoesNotHaveLeavesTheContentUnchanged()
    {
        var (page, builder) = Create();

        Assert.Throws<ArgumentException>(() => builder.DrawText("\u4E2D", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 10, 0, 0));
        Assert.Empty(page.GetContentData());
    }

    [Fact]
    public void EllipseIsFourCurves()
    {
        var (page, builder) = Create();
        builder.Circle(0, 0, 10).Fill();

        var content = Encoding.ASCII.GetString(page.GetContentData());
        Assert.Equal(4, content.Split(" c\n").Length - 1);
        Assert.StartsWith("10 0 m\n10 5.522847 5.522847 10 0 10 c", content, StringComparison.Ordinal);
    }

    [Fact]
    public void GraphicsStateParameters()
    {
        var (page, builder) = Create();
        var state = new PdfExtGState { FillAlpha = 0.5, StrokeAlpha = 0.25, BlendMode = PdfBlendMode.Multiply, LineWidth = 3, LineCap = PdfLineCap.Round, AlphaIsShape = false, OverprintMode = 1 };
        builder.SetGraphicsState(state).SetGraphicsState(state).SetGraphicsState(new PdfExtGState { SoftMask = PdfSoftMask.None });

        var states = page.Resources!.Get<PdfDictionary>(PdfNames.ExtGState)!;
        var first = states.Get<PdfDictionary>(PdfName.Create("GS1"))!;
        Assert.Equal("/GS1 gs\n/GS1 gs\n/GS2 gs\n", Encoding.ASCII.GetString(page.GetContentData()));
        Assert.Equal(0.5, first.GetNumber(PdfName.Create("ca")));
        Assert.Equal(0.25, first.GetNumber(PdfName.Create("CA")));
        Assert.Equal("Multiply", first.GetName(PdfName.Create("BM"))!.Value);
        Assert.Equal(1, first.GetNumber(PdfName.Create("LC")));
        Assert.False(first.GetBoolean(PdfName.Create("AIS"), defaultValue: true));
        Assert.Equal("None", states.Get<PdfDictionary>(PdfName.Create("GS2"))!.GetName(PdfNames.SMask)!.Value);
        Assert.Throws<InvalidOperationException>(() => builder.SetGraphicsState(new PdfExtGState { FillAlpha = 2 }));
    }

    [Fact]
    public void AxialAndRadialShadings()
    {
        var (page, builder) = Create();
        var axial = PdfShading.Axial(PdfDeviceColorSpace.Rgb, 0, 0, 100, 0, PdfFunction.Exponential(PdfColor.FromRgb(1, 0, 0), PdfColor.FromRgb(0, 0, 1)), extendStart: true, extendEnd: true);
        var radial = PdfShading.Radial(PdfDeviceColorSpace.Gray, 50, 50, 0, 50, 50, 50, PdfFunction.Gradient((0, PdfColor.White), (0.5, PdfColor.FromGray(0.5)), (1, PdfColor.Black)));
        builder.PaintShading(axial).PaintShading(radial).PaintShading(axial);

        var shadings = page.Resources!.Get<PdfDictionary>(PdfNames.Shading)!;
        var first = shadings.Get<PdfDictionary>(PdfName.Create("Sh1"))!;
        var function = first.Get<PdfDictionary>(PdfName.Create("Function"))!;
        var stitching = shadings.Get<PdfDictionary>(PdfName.Create("Sh2"))!.Get<PdfDictionary>(PdfName.Create("Function"))!;
        Assert.Equal("/Sh1 sh\n/Sh2 sh\n/Sh1 sh\n", Encoding.ASCII.GetString(page.GetContentData()));
        Assert.Equal(2, first.GetNumber(PdfName.Create("ShadingType")));
        Assert.Equal("DeviceRGB", first.GetName(PdfNames.ColorSpace)!.Value);
        Assert.Equal("[0 0 100 0]", first.Get<PdfArray>(PdfName.Create("Coords"))!.ToString());
        Assert.Equal("[true true]", first.Get<PdfArray>(PdfName.Create("Extend"))!.ToString());
        Assert.Equal("[1 0 0]", function.Get<PdfArray>(PdfName.Create("C0"))!.ToString());
        Assert.Equal(3, stitching.GetNumber(PdfName.Create("FunctionType")));
        Assert.Equal("[0.5]", stitching.Get<PdfArray>(PdfName.Create("Bounds"))!.ToString());
        Assert.Equal("[0 1 0 1]", stitching.Get<PdfArray>(PdfName.Create("Encode"))!.ToString());
    }

    [Theory]
    [InlineData(4, 3 * (1 + 8 + 6))]
    [InlineData(5, 4 * (8 + 6))]
    [InlineData(6, 1 + (12 * 8) + (4 * 6))]
    [InlineData(7, 1 + (16 * 8) + (4 * 6))]
    public void MeshShadings(int type, int dataLength)
    {
        var red = PdfColor.FromRgb(1, 0, 0);
        PdfPoint[] boundary = [new(0, 0), new(0, 1), new(0, 2), new(0, 3), new(1, 3), new(2, 3), new(3, 3), new(3, 2), new(3, 1), new(3, 0), new(2, 0), new(1, 0)];
        var shading = type switch
        {
            4 => PdfShading.TriangleMesh(PdfDeviceColorSpace.Rgb, [(new PdfMeshVertex(0, 0, red), new PdfMeshVertex(10, 0, red), new PdfMeshVertex(0, 10, red))]),
            5 => PdfShading.LatticeMesh(PdfDeviceColorSpace.Rgb, 2, [new(0, 0, red), new(10, 0, red), new(0, 10, red), new(10, 10, red)]),
            6 => PdfShading.CoonsPatchMesh(PdfDeviceColorSpace.Rgb, [new PdfPatch(boundary, [red, red, red, red])]),
            _ => PdfShading.TensorPatchMesh(PdfDeviceColorSpace.Rgb, [new PdfPatch(boundary, [red, red, red, red])]),
        };
        var (page, builder) = Create();
        builder.PaintShading(shading);

        var stream = page.Resources!.Get<PdfDictionary>(PdfNames.Shading)!.Get<PdfStream>(PdfName.Create("Sh1"))!;
        Assert.Equal(type, stream.Dictionary.GetNumber(PdfName.Create("ShadingType")));
        Assert.HasCount(dataLength, stream.GetDecodedData());
        Assert.HasCount(10, stream.Dictionary.Get<PdfArray>(PdfNames.Decode)!);
    }

    [Fact]
    public void CoonsPatchOfAGridHasTheInnerPointsOfTheGrid()
    {
        // The boundary of a bilinear grid: the inner points of the equivalent tensor-product patch are the inner points of the grid
        PdfPoint[] boundary = [new(0, 0), new(0, 1), new(0, 2), new(0, 3), new(1, 3), new(2, 3), new(3, 3), new(3, 2), new(3, 1), new(3, 0), new(2, 0), new(1, 0)];
        var patch = new PdfPatch(boundary, [PdfColor.Black, PdfColor.Black, PdfColor.Black, PdfColor.Black]);

        var inner = patch.GetPoints(includeInnerPoints: true).Skip(12).ToArray();

        Assert.Equal([new PdfPoint(1, 1), new PdfPoint(1, 2), new PdfPoint(2, 2), new PdfPoint(2, 1)], inner.Select(point => new PdfPoint(Math.Round(point.X, 9, MidpointRounding.AwayFromZero), Math.Round(point.Y, 9, MidpointRounding.AwayFromZero))));
        Assert.True(patch.InnerPoints.IsEmpty);
    }

    [Fact]
    public void FunctionsAreChecked()
    {
        var rgb = PdfFunction.Exponential(PdfColor.FromRgb(1, 0, 0), PdfColor.FromRgb(0, 1, 0));

        Assert.Throws<ArgumentException>(() => PdfShading.Axial(PdfDeviceColorSpace.Gray, 0, 0, 1, 0, rgb));
        Assert.Throws<ArgumentException>(() => PdfFunction.Exponential([0], [0, 1]));
        Assert.Throws<ArgumentException>(() => PdfFunction.Stitching([rgb, rgb], [2]));
        Assert.Throws<ArgumentException>(() => PdfFunction.Gradient((0, PdfColor.Black), (1, PdfColor.FromRgb(1, 1, 1))));
        Assert.Throws<ArgumentException>(() => PdfFunction.Sampled([2], 8, [0, 1], [0, 1], [0]));
        Assert.Throws<ArgumentException>(() => PdfFunction.PostScript("dup", [0, 1], [0, 1]));
        Assert.Equal(1, rgb.InputCount);
        Assert.Equal(3, rgb.OutputCount);
    }

    [Fact]
    public void SampledAndPostScriptFunctionsAreStreams()
    {
        var (page, builder) = Create();
        var sampled = PdfFunction.Sampled([2], 8, [0, 1], [0, 1, 0, 1, 0, 1], [255, 0, 0, 0, 255, 0]);
        var postScript = PdfFunction.PostScript("{ exch 0 3 -1 roll }", [0, 1, 0, 1], [0, 1, 0, 1, 0, 1]);
        builder.PaintShading(PdfShading.Axial(PdfDeviceColorSpace.Rgb, 0, 0, 1, 0, sampled)).PaintShading(PdfShading.FunctionBased(PdfDeviceColorSpace.Rgb, postScript, matrix: new PdfMatrix(100, 0, 0, 100, 0, 0)));

        var shadings = page.Resources!.Get<PdfDictionary>(PdfNames.Shading)!;
        var sampledStream = shadings.Get<PdfDictionary>(PdfName.Create("Sh1"))!.Get<PdfStream>(PdfName.Create("Function"))!;
        var postScriptStream = shadings.Get<PdfDictionary>(PdfName.Create("Sh2"))!.Get<PdfStream>(PdfName.Create("Function"))!;
        Assert.Equal([255, 0, 0, 0, 255, 0], sampledStream.GetDecodedData());
        Assert.Equal("[2]", sampledStream.Dictionary.Get<PdfArray>(PdfName.Create("Size"))!.ToString());
        Assert.Equal("{ exch 0 3 -1 roll }", Encoding.ASCII.GetString(postScriptStream.GetDecodedData()));
        Assert.Equal(4, postScriptStream.Dictionary.GetNumber(PdfName.Create("FunctionType")));
    }

    [Fact]
    public void Patterns()
    {
        var (page, builder) = Create();
        var document = page.Document;
        var colored = document.CreateTilingPattern(new PdfRectangle(0, 0, 10, 10), 10, 10);
        colored.CreateContentBuilder().SetFillRgb(1, 0, 0).Rectangle(0, 0, 5, 5).Fill();
        var stencil = document.CreateTilingPattern(new PdfRectangle(0, 0, 10, 10), 10, 10, isColored: false);
        stencil.CreateContentBuilder().Rectangle(0, 0, 5, 5).Fill();
        var shading = new PdfShadingPattern(PdfShading.Axial(PdfDeviceColorSpace.Gray, 0, 0, 1, 0, PdfFunction.Exponential([0], [1])), new PdfMatrix(100, 0, 0, 100, 0, 0));
        builder.SetFillPattern(colored).SetStrokePattern(shading).SetFillPattern(stencil, PdfColor.FromRgb(0, 0, 1)).SetStrokePattern(stencil, PdfColor.FromRgb(0, 1, 0));

        Assert.Equal("/Pattern cs\n/P1 scn\n/Pattern CS\n/P2 SCN\n/CS1 cs\n0 0 1 /P3 scn\n/CS1 CS\n0 1 0 /P3 SCN\n", Encoding.ASCII.GetString(page.GetContentData()));
        Assert.Equal("[/Pattern /DeviceRGB]", page.Resources!.Get<PdfDictionary>(PdfNames.ColorSpace)!.Get<PdfArray>(PdfName.Create("CS1"))!.ToString());
        var stencilStream = page.Resources.Get<PdfDictionary>(PdfNames.Pattern)!.Get<PdfStream>(PdfName.Create("P3"))!;
        Assert.Equal(2, stencilStream.Dictionary.GetNumber(PdfName.Create("PaintType")));
        Assert.Equal("0 0 5 5 re\nf\n", Encoding.ASCII.GetString(stencilStream.GetDecodedData()));
        Assert.Throws<ArgumentException>(() => builder.SetFillPattern(stencil));
        Assert.Throws<ArgumentException>(() => builder.SetFillPattern(colored, PdfColor.Black));
        Assert.Throws<ArgumentException>(() => builder.SetFillPattern(new PdfDocument().CreateTilingPattern(new PdfRectangle(0, 0, 1, 1), 1, 1)));
    }

    [Fact]
    public void FormsAndSoftMasks()
    {
        var (page, builder) = Create();
        var document = page.Document;
        var form = document.CreateForm(new PdfRectangle(0, 0, 50, 50), new PdfMatrix(2, 0, 0, 2, 0, 0));
        form.CreateContentBuilder().SetFillRgb(0, 1, 0).Rectangle(0, 0, 50, 50).Fill();
        var group = document.CreateForm(new PdfRectangle(0, 0, 100, 100), group: new PdfTransparencyGroup { ColorSpace = PdfDeviceColorSpace.Gray, Isolated = true, Knockout = true });
        group.CreateContentBuilder().SetFillGray(1).Rectangle(0, 0, 50, 100).Fill();
        builder.DrawForm(form).SetGraphicsState(new PdfExtGState { SoftMask = PdfSoftMask.FromLuminosity(group, PdfColor.Black) }).DrawForm(form);

        var xobjects = page.Resources!.Get<PdfDictionary>(PdfNames.XObject)!;
        var mask = page.Resources.Get<PdfDictionary>(PdfNames.ExtGState)!.Get<PdfDictionary>(PdfName.Create("GS1"))!.Get<PdfDictionary>(PdfNames.SMask)!;
        var groupDictionary = group.Reference.Resolve() is PdfStream stream ? stream.Dictionary.Get<PdfDictionary>(PdfNames.Group)! : null;
        Assert.Equal("/Fm1 Do\n/GS1 gs\n/Fm1 Do\n", Encoding.ASCII.GetString(page.GetContentData()));
        Assert.Single(xobjects);
        Assert.Equal("[2 0 0 2 0 0]", xobjects.Get<PdfStream>(PdfName.Create("Fm1"))!.Dictionary.Get<PdfArray>(PdfNames.Matrix)!.ToString());
        Assert.Equal("Luminosity", mask.GetName(PdfNames.S)!.Value);
        Assert.Same(group.Reference, mask[PdfNames.G]);
        Assert.Equal("[0]", mask.Get<PdfArray>(PdfName.Create("BC"))!.ToString());
        Assert.Equal("Transparency", groupDictionary!.GetName(PdfNames.S)!.Value);
        Assert.True(groupDictionary.GetBoolean(PdfNames.I));
        Assert.True(groupDictionary.GetBoolean(PdfNames.K));
        Assert.Throws<ArgumentException>(() => PdfSoftMask.FromLuminosity(form));
        Assert.Throws<ArgumentException>(() => builder.DrawForm(new PdfDocument().CreateForm(new PdfRectangle(0, 0, 1, 1))));
    }

    private static (PdfPage Page, PdfContentBuilder Builder) Create()
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A4);
        return (page, page.CreateContentBuilder());
    }

    [Fact]
    public void Example_TextBox()
    {
        var document = new PdfDocument();
        var builder = document.Pages.Add(PdfSize.A5).CreateContentBuilder();
        var font = PdfFont.GetStandardFont(PdfStandardFont.Helvetica);
        var text = "The quick brown fox jumps over the lazy dog. " + string.Concat(Enumerable.Repeat("Lorem ipsum dolor sit amet. ", 20));

        #region Pdf_TextBox
        // The text is broken into lines that fit the width of the box; what does not fit in its height is returned
        builder.DrawTextBox(text, font, 10, new PdfRectangle(50, 400, 250, 550), new PdfTextBoxOptions { Alignment = PdfTextAlignment.Justify }, out var remaining);
        if (remaining.Length > 0)
        {
            builder.DrawTextBox(remaining, font, 10, new PdfRectangle(50, 100, 250, 380));
        }
        #endregion

        Assert.NotEmpty(remaining);
        Assert.StartsWith("The quick brown fox", PdfDocument.Open(document.ToByteArray()).Pages[0].ExtractText(), StringComparison.Ordinal);
    }

    [Fact]
    public void Example_TextBoxPages()
    {
        var text = string.Concat(Enumerable.Range(0, 3000).Select(i => string.Create(CultureInfo.InvariantCulture, $"word{i} ")));

        #region Pdf_TextBoxPages
        var document = new PdfDocument();
        var font = PdfFont.GetStandardFont(PdfStandardFont.Helvetica);

        // Each page starts at the first line that did not fit the previous one
        var index = 0;
        while (index < text.Length)
        {
            var builder = document.Pages.Add(PdfSize.A4).CreateContentBuilder();
            builder.DrawTextBox(text, index, font, 11, new PdfRectangle(50, 50, 545, 792), options: null, out index);
        }
        #endregion

        Assert.Equal(6, document.Pages.Count);
        Assert.Equal(text.TrimEnd(' ').Split(' '), document.Pages.SelectMany(page => page.ExtractText().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));
    }

    [Theory]
    [InlineData(PdfTextAlignment.Left, "10")]
    [InlineData(PdfTextAlignment.Center, "22")]
    [InlineData(PdfTextAlignment.Right, "34")]
    [InlineData(PdfTextAlignment.Justify, "10")]
    public void TextBoxLines(PdfTextAlignment alignment, string x)
    {
        // Courier: every glyph is 600 units wide, 6 points at 10 points; the box is 10 characters wide
        var (page, builder) = Create();
        var font = PdfFont.GetStandardFont(PdfStandardFont.Courier);
        builder.DrawTextBox("aaaaaa bbbbbbbbbbbbbbbbbbbbbbbbb c\nd", font, 10, new PdfRectangle(10, 0, 70, 200), new PdfTextBoxOptions { Alignment = alignment, LineHeight = 2 }, out var remaining);

        Assert.Equal("", remaining);
        var content = Encoding.ASCII.GetString(page.GetContentData());
        var lines = content.Split('\n').Where(line => line.EndsWith(" Tj", StringComparison.Ordinal)).ToList();
        Assert.Equal(["(aaaaaa) Tj", "(bbbbbbbbbb) Tj", "(bbbbbbbbbb) Tj", "(bbbbb c) Tj", "(d) Tj"], lines);

        // The first baseline is below the top by the ascent (629 units), the next ones 20 points lower; the lines of one word are not justified
        Assert.Contains("1 0 0 1 " + x + " 193.71 Tm", content, StringComparison.Ordinal);
        Assert.Contains("1 0 0 1 10 173.71 Tm", content, StringComparison.Ordinal);
    }

    [Fact]
    public void TextBoxReturnsWhatDoesNotFit()
    {
        var (page, builder) = Create();
        var font = PdfFont.GetStandardFont(PdfStandardFont.Courier);

        // 12 points high: one line of 10 points (ascent 6.29 + descent 1.57) fits, not two; the baseline is 12 - 6.29
        builder.DrawTextBox("one two three", font, 10, new PdfRectangle(0, 0, 30, 12), options: null, out var remaining);
        Assert.Equal("two three", remaining);
        Assert.Throws<ArgumentException>(() => builder.DrawTextBox("\u4E2D", font, 10, new PdfRectangle(0, 0, 30, 12)));
        builder.DrawTextBox("x", font, 10, new PdfRectangle(0, 0, 30, 2), options: null, out remaining);
        Assert.Equal("x", remaining);

        Assert.Equal("BT\n/F1 10 Tf\n1 0 0 1 0 5.71 Tm\n(one) Tj\nET\n", Encoding.ASCII.GetString(page.GetContentData()));
    }

    [Fact]
    public void TextBoxStartsAtAPositionOfTheText()
    {
        const string Text = "\u4E2Done two three";
        var (page, builder) = Create();
        var font = PdfFont.GetStandardFont(PdfStandardFont.Courier);
        var line = new PdfRectangle(0, 0, 30, 12);

        // The text before the position is not read: the font does not have its first character
        Assert.Same(builder, builder.DrawTextBox(Text, 1, font, 10, line, options: null, out var next));
        Assert.Equal(Text.IndexOf("two", StringComparison.Ordinal), next);
        Assert.Equal("BT\n/F1 10 Tf\n1 0 0 1 0 5.71 Tm\n(one) Tj\nET\n", Encoding.ASCII.GetString(page.GetContentData()));

        // No line fits, or there is no text left
        builder.DrawTextBox(Text, 5, font, 10, new PdfRectangle(0, 0, 30, 2), options: null, out next);
        Assert.Equal(5, next);
        builder.DrawTextBox(Text, Text.Length, font, 10, line, options: null, out next);
        Assert.Equal(Text.Length, next);
        builder.DrawTextBox("", 0, font, 10, line, options: null, out next);
        Assert.Equal(0, next);

        var content = page.GetContentData();
        Assert.Throws<ArgumentException>(() => builder.DrawTextBox(Text, 0, font, 10, line, options: null, out _));
        Assert.Throws<ArgumentException>(() => builder.DrawTextBox("one two \u4E2D", 4, font, 10, line, options: null, out _));
        Assert.Equal("startIndex", Assert.Throws<ArgumentOutOfRangeException>(() => builder.DrawTextBox(Text, -1, font, 10, line, options: null, out _)).ParamName);
        Assert.Equal("startIndex", Assert.Throws<ArgumentOutOfRangeException>(() => builder.DrawTextBox(Text, Text.Length + 1, font, 10, line, options: null, out _)).ParamName);
        Assert.Equal(content, page.GetContentData());
    }

    [Fact]
    public void JustifiedTextBoxesStretchTheSpaces()
    {
        var font = PdfFont.Load(File.ReadAllBytes(TestHarness.RepositoryPaths.Fonts / "noto-sans" / "NotoSans-Regular.subset.ttf"));
        var document = new PdfDocument();
        var builder = document.Pages.Add(PdfSize.A5).CreateContentBuilder();
        builder.DrawTextBox("Office AVATAR Office AVATAR Office", font, 12, new PdfRectangle(0, 0, 120, 100), new PdfTextBoxOptions { Alignment = PdfTextAlignment.Justify });

        var text = PdfDocument.Open(document.ToByteArray()).Pages[0].ExtractText();
        Assert.Contains("Office", text, StringComparison.Ordinal);
        Assert.Contains("AVATAR", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("extra\u00ADordinary word", new[] { "(extra-) Tj", "(ordinary) Tj", "(word) Tj" })]
    [InlineData("a\u00ADb", new[] { "(ab) Tj" })]
    [InlineData("one\u2029two", new[] { "(one) Tj", "(two) Tj" })]
    [InlineData("well-knowing words", new[] { "(well-) Tj", "(knowing) Tj", "(words) Tj" })]
    public void TextBoxBreaksAtUnicodeBreakOpportunities(string text, string[] expected)
    {
        // Courier: 6 points per character at 10 points; the box is 10 characters wide
        var (page, builder) = Create();
        builder.DrawTextBox(text, PdfFont.GetStandardFont(PdfStandardFont.Courier), 10, new PdfRectangle(0, 0, 60, 200));

        var lines = Encoding.ASCII.GetString(page.GetContentData()).Split('\n').Where(line => line.EndsWith(" Tj", StringComparison.Ordinal)).ToArray();
        Assert.Equal(expected, lines);
    }

    [Theory]
    [InlineData("path/\u200Bto/\u200Bfile", 300, "path/to/file")]
    [InlineData("path/\u200Btoto/\u200Bfile", 30, "path/|toto/|file")]
    [InlineData("aaaa\u200Bbbbb", 30, "aaaa|bbbb")]
    [InlineData("a\tb", 300, "a b")]
    [InlineData("aaaa\tbbbb", 30, "aaaa|bbbb")]
    [InlineData("\u200B", 300, "")]
    public void ZeroWidthSpacesAreNotShownAndTabsAreSpaces(string text, double width, string expected)
    {
        foreach (var font in (PdfFont[])[PdfFont.GetStandardFont(PdfStandardFont.Courier), PdfFont.GetStandardFont(PdfStandardFont.Helvetica)])
        {
            var (page, builder) = Create();
            builder.DrawTextBox(text, font, 10, new PdfRectangle(50, 50, 50 + width, 300), options: null, out var remaining);
            Assert.Equal("", remaining);
            Assert.Equal(expected, page.ExtractText().ReplaceLineEndings("|"));

            // The columns are as wide as the text drawn
            var (tablePage, tableBuilder) = Create();
            var table = new PdfTable(new PdfTableColumn(width == 300 ? PdfTableColumnWidth.Auto : PdfTableColumnWidth.Fixed(width))) { Font = font, FontSize = 10, CellPadding = 0 };
            table.AddRow(text);
            tableBuilder.DrawTable(table, new PdfRectangle(50, 50, 350, 300));
            Assert.Equal(expected, tablePage.ExtractText().ReplaceLineEndings("|"));
            if (width == 300)
            {
                Assert.Equal(font.GetTextWidth(expected, 10), table.GetColumnWidths(300)[0], tolerance: 1e-9);
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void ALongTextContinuesInOtherTextBoxesAndCells()
    {
        var random = new Random(42);
        PdfFont[] fonts = [PdfFont.GetStandardFont(PdfStandardFont.Helvetica), PdfFont.FromFace(LoadNotoSans())];
        var area = new PdfRectangle(50, 50, 200, 150);
        foreach (var font in fonts)
        {
            var words = Enumerable.Range(0, 300).Select(_ => new string('x', random.Next(1, 9)) + random.Next(12) switch { 0 => "\n", 1 => "\u00AD", 2 => "\n\n", 3 => "  ", 4 => "-", _ => " " });
            var text = string.Concat(words);
            var lines = PdfTextWrapper.Wrap(text, font, 10, area.Width);

            // The text left is the text from the line after those drawn, as when the whole text is laid out
            var drawn = 0;
            var remaining = text;
            var index = 0;
            while (remaining.Length > 0)
            {
                var (page, builder) = Create();
                builder.DrawTextBox(remaining, font, 10, area, new PdfTextBoxOptions { LineHeight = 1 }, out remaining);

                // The position gives the same pages as the text left
                var (indexPage, indexBuilder) = Create();
                indexBuilder.DrawTextBox(text, index, font, 10, area, new PdfTextBoxOptions { LineHeight = 1 }, out index);
                Assert.Equal(text.Length - remaining.Length, index);
                Assert.Equal(page.GetContentData(), indexPage.GetContentData());
                var count = page.ExtractTextLayout().Lines.Count;
                Assert.True(count > 0);
                while (count > 0)
                {
                    count -= lines[drawn].Text.Length > 0 ? 1 : 0;
                    drawn++;
                }

                while (drawn < lines.Count && lines[drawn].Text.Length == 0 && lines[drawn].Start < text.Length - remaining.Length)
                {
                    drawn++;
                }

                Assert.Equal(drawn < lines.Count ? text[lines[drawn].Start..] : "", remaining);
            }

            Assert.Equal(lines.Count, drawn);

            // A character the font does not have is an error of the first part, wherever it is
            var error = text + "\u65E5";
            Assert.Contains("U+65E5", Assert.Throws<ArgumentException>(() => Create().Builder.DrawTextBox(error, font, 10, area)).Message, StringComparison.Ordinal);
            var table = new PdfTable(new PdfTableColumn()) { Font = font };
            table.AddRow(error);
            Assert.Contains("U+65E5", Assert.Throws<ArgumentException>(() => Create().Builder.DrawTable(table, area)).Message, StringComparison.Ordinal);

            // The cells split between rectangles have the lines of the whole text
            table = new PdfTable(new PdfTableColumn()) { Font = font, FontSize = 10, CellPadding = 0 };
            table.AddRow(text);
            var cellLines = new List<string>();
            PdfTableDrawResult? result = null;
            do
            {
                var (page, builder) = Create();
                result = builder.DrawTable(table, area, result);
                cellLines.AddRange(page.ExtractTextLayout().Lines.Select(line => line.Text));
            }
            while (!result.IsComplete);

            Assert.Equal(lines.Select(line => line.Text.Replace("  ", " ", StringComparison.Ordinal)).Where(line => line.Length > 0), cellLines.Select(line => line.Replace("  ", " ", StringComparison.Ordinal)));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheAllocationsOfALongTextAreLinear(bool embedded)
    {
        var font = embedded ? PdfFont.FromFace(LoadNotoSans()) : PdfFont.GetStandardFont(PdfStandardFont.Helvetica);
        var area = new PdfRectangle(50, 50, 550, 800);
        Measure(DrawCell, 1000);
        Measure(DrawTextBoxes, 1000);
        Measure(DrawTextBoxesFromPositions, 1000);

        // The cells, and the text boxes that continue from a position: linear. The text boxes that return the text left:
        // linear without these strings, which are the result of the method
        Assert.True(Measure(DrawCell, 32_000) < 2.5 * Measure(DrawCell, 16_000));
        Assert.True(Measure(DrawTextBoxesFromPositions, 32_000) < 2.5 * Measure(DrawTextBoxesFromPositions, 16_000));
        Assert.True(Measure(DrawTextBoxes, 32_000) < 2.5 * Measure(DrawTextBoxes, 16_000));

        long Measure(Func<string, long> draw, int words)
        {
            var text = string.Concat(Enumerable.Repeat("xxxx xx xxxxx ", words / 3));
            var before = GC.GetAllocatedBytesForCurrentThread();
            var remainingTexts = draw(text);
            return GC.GetAllocatedBytesForCurrentThread() - before - remainingTexts;
        }

        long DrawTextBoxes(string text)
        {
            var document = new PdfDocument();
            var remainingTexts = 0L;
            while (text.Length > 0)
            {
                document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawTextBox(text, font, 10, area, options: null, out text);
                remainingTexts += text.Length * sizeof(char);
            }

            return remainingTexts;
        }

        long DrawTextBoxesFromPositions(string text)
        {
            var document = new PdfDocument();
            var index = 0;
            while (index < text.Length)
            {
                document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawTextBox(text, index, font, 10, area, options: null, out index);
            }

            return 0;
        }

        long DrawCell(string text)
        {
            var document = new PdfDocument();
            var table = new PdfTable(new PdfTableColumn()) { Font = font };
            table.AddRow(text);
            PdfTableDrawResult? result = null;
            do
            {
                result = document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawTable(table, area, result);
            }
            while (!result.IsComplete);

            return 0;
        }
    }

    [Fact]
    public void TextBoxHyphenatesTheWordThatDoesNotFit()
    {
        var (page, builder) = Create();
        var font = PdfFont.GetStandardFont(PdfStandardFont.Courier);
        var options = new PdfTextBoxOptions { Hyphenator = new PdfPatternHyphenator(Hyphenator.Parse("hy3ph he2n hena4 hen5at 1na n2at 1tio 2io")) };

        // hy-phen-ation: "the hyphen-" is 11 characters, "the hy-" fits in 10
        builder.DrawTextBox("the hyphenation", font, 10, new PdfRectangle(0, 0, 60, 12), options, out var remaining);

        Assert.Equal("phenation", remaining);
        Assert.Equal("BT\n/F1 10 Tf\n1 0 0 1 0 5.71 Tm\n(the hy-) Tj\nET\n", Encoding.ASCII.GetString(page.GetContentData()));
    }

    [Fact]
    public void TextBoxUsesACustomHyphenator()
    {
        var (page, builder) = Create();
        builder.DrawTextBox("abcdefghijklmnop", PdfFont.GetStandardFont(PdfStandardFont.Courier), 10, new PdfRectangle(0, 0, 60, 200), new PdfTextBoxOptions { Hyphenator = new EveryFourLettersHyphenator() });

        var lines = Encoding.ASCII.GetString(page.GetContentData()).Split('\n').Where(line => line.EndsWith(" Tj", StringComparison.Ordinal)).ToArray();
        Assert.Equal(["(abcdefgh-) Tj", "(ijklmnop) Tj"], lines);
    }

    [Fact]
    public void TextBoxBreaksALongWord()
    {
        const int Length = 1 << 20;
        var (_, builder) = Create();

        // 10 characters per line: the 3 lines of the box, then the rest of the word
        builder.DrawTextBox(new string('x', Length), PdfFont.GetStandardFont(PdfStandardFont.Courier), 10, new PdfRectangle(0, 0, 60, 36), options: null, out var remaining);

        Assert.HasCount(Length - 30, remaining);
    }

    [Theory]
    [InlineData("x", 1 << 20, 60, 10)]
    [InlineData("x", 1 << 18, 0, 1)]
    [InlineData("x", 1 << 20, 60_000, 10_000)]
    [InlineData("\u2014", 1 << 18, 120, 20)]
    [InlineData("a-", 1 << 20, 1e12, 1 << 20)]
    public void LongTextsAreBrokenIntoLines(string repeated, int length, double width, int charactersPerLine)
    {
        var text = string.Concat(Enumerable.Repeat(repeated, length / repeated.Length));
        var lines = PdfTextWrapper.Wrap(text, PdfFont.GetStandardFont(PdfStandardFont.Courier), 10, width);

        // The font of 600 units per character
        Assert.HasCount((length + charactersPerLine - 1) / charactersPerLine, lines);
        for (var i = 0; i < lines.Count; i++)
        {
            var start = i * charactersPerLine;
            if (lines[i].Start != start || lines[i].EndsParagraph != (i == lines.Count - 1) || lines[i].Text.Length != Math.Min(charactersPerLine, length - start))
            {
                Assert.Fail($"The line {i} is not expected: {lines[i].Start}, {lines[i].Text.Length}, {lines[i].EndsParagraph}");
            }
        }

        Assert.Equal(text, string.Concat(lines.Select(line => line.Text)));
    }

    [Fact]
    public void LongRunsOfSpacesAndSoftHyphensAreBrokenIntoLines()
    {
        const int Length = 1 << 18;
        var font = PdfFont.GetStandardFont(PdfStandardFont.Courier);

        // The spaces are at the ends of the lines, where they are not shown
        var lines = PdfTextWrapper.Wrap(new string('x', Length) + new string(' ', Length) + "y", font, 10, 60);
        Assert.HasCount((Length / 10) + 2, lines);
        Assert.Equal(new PdfTextWrapper.Line("y", 2 * Length, EndsParagraph: true), lines[^1]);

        // A line of 9 letters, and a hyphen
        lines = PdfTextWrapper.Wrap(string.Concat(Enumerable.Repeat("abc\u00AD", Length)), font, 10, 60);
        Assert.HasCount((Length / 3) + 1, lines);
        Assert.Equal(new PdfTextWrapper.Line("abcabcabc-", 12, EndsParagraph: false), lines[1]);

        lines = PdfTextWrapper.Wrap(new string('\u00AD', Length), font, 10, 60);
        Assert.Equal([new PdfTextWrapper.Line("", 0, EndsParagraph: true)], lines);

        lines = PdfTextWrapper.Wrap(string.Concat(Enumerable.Repeat("\u200B\t", Length)), font, 10, 60);
        Assert.Equal([new PdfTextWrapper.Line("", 2 * Length, EndsParagraph: true)], lines);
    }

    [Fact]
    public void LongWordIsHyphenated()
    {
        const int Length = 1 << 16;
        var hyphenator = new EveryFourLettersHyphenator();
        var lines = PdfTextWrapper.Wrap("1 " + new string('x', Length) + "1yy", PdfFont.GetStandardFont(PdfStandardFont.Courier), 10, 60, hyphenator);

        Assert.HasCount((Length / 8) + 1, lines);
        Assert.Equal(new PdfTextWrapper.Line("1 xxxx-", 0, EndsParagraph: false), lines[0]);
        Assert.Equal(new PdfTextWrapper.Line("xxxxxxxx-", 6, EndsParagraph: false), lines[1]);

        // The word to hyphenate is the rest of the word, for each line
        Assert.Equal([Length, .. Enumerable.Range(0, (Length / 8) - 1).Select(line => Length - 4 - (line * 8))], hyphenator.WordLengths);
    }

    [Theory]
    [MemberData(nameof(StandardFonts))]
    public void LinesDoNotDependOnTheMeasureOfTheTexts(PdfStandardFont standardFont)
    {
        string[] texts =
        [
            "", " ", "\n", "x", "\u00AD", "-", "Hello world", "  leading and trailing  ", "supercalifragilistic\u00ADexpialidocious\u00AD",
            "a\u00ADb\u00ADc\u00AD\u00AD d\u00AD ", "a\r\nb\n\nc\u2028d\v\fe\u0085", "non\u00A0breaking\u00A0spaces here", "a\u200Bb", "a \u200B\t\u2003 b", "one-two-three \u2014 four/five",
            "tab\tin a word", "(\u20AC12.50)   ) \u00E9t\u00E9", "\uD83D\uDE00", "a\uD83D\u00AD\uDE00b", "word \uD83D", "\u65E5\u672C\u8A9E word", "e\u0301e\u0301", "\u2714\u2708 \u275D", "\u03B1\u03B2\u00AD\u2211 \u221E",
        ];
        double[] sizes = [10, 7.3, 0, -3, 1e300, double.Epsilon, double.PositiveInfinity, double.NaN];
        var font = PdfFont.GetStandardFont(standardFont);
        Assert.True(font.HasCharacterWidths);
        foreach (var text in texts)
        {
            foreach (var size in sizes)
            {
                // The widths around those of the starts of the text, where rounding could change a line
                var widths = new List<double> { 0, -1, 12, 60, 1e9, double.PositiveInfinity, double.NaN };
                for (var i = 1; i <= text.Length; i += 3)
                {
                    if (font.CanEncode(text[..i]))
                    {
                        var width = font.GetTextWidth(text[..i], size);
                        widths.AddRange([width, Math.BitIncrement(width), Math.BitDecrement(width)]);
                    }
                }

                foreach (var width in widths)
                {
                    foreach (var hyphenate in (bool[])[false, true])
                    {
                        Assert.Equal(Wrap(text, font, size, width, hyphenate, useCharacterWidths: false), Wrap(text, font, size, width, hyphenate, useCharacterWidths: true));
                    }
                }
            }
        }
    }

    public static TheoryData<PdfStandardFont> StandardFonts => [.. Enum.GetValues<PdfStandardFont>()];

    [Theory]
    [InlineData("noto-sans/NotoSans-Regular.subset.ttf", "x", 1 << 17)]
    [InlineData("noto-sans/NotoSans-Regular.subset.ttf", "AVTo", 1 << 17)]
    [InlineData("noto-sans/NotoSans-Regular.subset.ttf", "x\u0301", 1 << 16)]
    [InlineData("noto-naskh-arabic/NotoNaskhArabic-Regular.subset.ttf", "\u0628", 1 << 16)]
    [InlineData("noto-sans-devanagari/NotoSansDevanagari-Regular.ttf", "\u0915\u093F", 1 << 16)]
    [InlineData("synthetic/aat-morphing.ttf", "A", 1 << 16)]
    public void LongWordsAreBrokenIntoLinesWithAnEmbeddedFont(string fontPath, string repeated, int length)
    {
        var text = string.Concat(Enumerable.Repeat(repeated, length / repeated.Length));
        var font = PdfFont.Load(TestHarness.RepositoryPaths.Fonts / fontPath);
        Assert.False(font.HasCharacterWidths);
        var lines = PdfTextWrapper.Wrap(text, font, 10, 80);

        Assert.Equal(text, string.Concat(lines.Select(line => line.Text)));
        Assert.InRange(lines.Count, length / 64, length);
        Assert.True(lines[^1].EndsParagraph);
        for (var i = 0; i < lines.Count - 1; i++)
        {
            // The line fits, and does not with the next character
            if (lines[i].EndsParagraph || font.GetTextWidth(lines[i].Text, 10) > 80 || font.GetTextWidth(lines[i].Text + repeated, 10) <= 80)
            {
                Assert.Fail($"The line {i} is not expected: {lines[i].Text}");
            }
        }
    }

    [Theory]
    [InlineData("x", 16_384, 30_000)]
    [InlineData("x\u00AD", 16_384, 30)]
    public void TheLinesOfALongWordAreMeasuredFromTheirStart(string repeated, int length, double width)
    {
        var font = PdfFont.Load(TestHarness.RepositoryPaths.Fonts / "noto-sans/NotoSans-Regular.subset.ttf");
        var text = string.Concat(Enumerable.Repeat(repeated, length / repeated.Length));
        PdfTextWrapper.Wrap(text[..64], font, 10, width);

        // Measuring the word again for each of its characters or of its lines allocates more than 500 MB
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var lines = PdfTextWrapper.Wrap(text, font, 10, width);
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;

        Assert.True(allocated < 200_000_000, $"{allocated} bytes allocated");
        Assert.HasCountGreaterThan(1, lines);
        for (var i = 0; i < lines.Count - 1; i++)
        {
            Assert.True(font.GetTextWidth(lines[i].Text, 10) <= width);
            Assert.True(font.GetTextWidth(lines[i].Text.TrimEnd('-') + (repeated.Length > 1 ? "x-" : "x"), 10) > width);
        }
    }

    [Fact]
    public void LongWordIsHyphenatedWithAnEmbeddedFont()
    {
        const int Length = 1 << 15;
        var hyphenator = new EveryFourLettersHyphenator();
        var font = PdfFont.Load(TestHarness.RepositoryPaths.Fonts / "noto-sans/NotoSans-Regular.subset.ttf");
        var lines = PdfTextWrapper.Wrap(new string('x', Length), font, 10, 80, hyphenator);

        // 12 letters and a hyphen: 13 letters and a half are as wide as the line
        Assert.HasCount((Length + 11) / 12, lines);
        Assert.Equal(new PdfTextWrapper.Line("xxxxxxxxxxxx-", 12, EndsParagraph: false), lines[1]);
        Assert.Equal(Enumerable.Range(0, lines.Count - 1).Select(line => Length - (line * 12)), hyphenator.WordLengths);
    }

    [Fact]
    public void LongWordsAreBrokenBetweenTheirClustersBeforeACharacterWithoutGlyph()
    {
        // No hyphenated start of a word fits: each grapheme cluster is a line. The character without glyph at the end of
        // the paragraph does not prevent the starts of the words that are wider than two lines from being skipped
        var font = PdfFont.Load(TestHarness.RepositoryPaths.Fonts / "noto-sans/NotoSans-Regular.subset.ttf");
        var word = new string('x', 300) + string.Concat(Enumerable.Repeat("AVTo\u0301", 60));
        var hyphenator = new EveryLetterHyphenator();
        var lines = PdfTextWrapper.Wrap(word, font, 10, 0, hyphenator);

        var clusters = new List<string>();
        var enumerator = StringInfo.GetTextElementEnumerator(word);
        while (enumerator.MoveNext())
        {
            clusters.Add((string)enumerator.Current);
        }

        Assert.Equal(clusters, lines.Select(line => line.Text));
        var error = Assert.Throws<ArgumentException>(() => PdfTextWrapper.Wrap(word + " " + word + " \u65E5", font, 10, 0, hyphenator));
        Assert.Contains("U+65E5", error.Message, StringComparison.Ordinal);

        // The same lines, hyphenated words and errors as when the whole texts are measured
        var shortWord = "xxxxxxxxxxAVTo\u0301AVTo\u0301xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx";
        foreach (var shortText in (string[])[shortWord + " " + shortWord, shortWord + " " + shortWord + " \u65E5", shortWord + "\u65E5"])
        {
            foreach (var width in (double[])[0, 12, 80])
            {
                Assert.Equal(Wrap(shortText, font, 10, width, hyphenate: true, useCharacterWidths: true, usePrefixes: false), Wrap(shortText, font, 10, width, hyphenate: true, useCharacterWidths: true));
            }
        }
    }

    [Theory]
    [InlineData("noto-sans/NotoSans-Regular.subset.ttf")]
    [InlineData("noto-naskh-arabic/NotoNaskhArabic-Regular.subset.ttf")]
    [InlineData("noto-sans-cjk/NotoSansCJKjp-Regular.subset.otf")]
    [InlineData("noto-sans-hebrew/NotoSansHebrew-Regular.ttf")]
    [InlineData("synthetic/aat-morphing.ttf")]
    public void LinesDoNotDependOnThePrefixesOfTheTexts(string fontPath)
    {
        var x = new string('x', 100);
        string[] texts =
        [
            "", "x", "Hello world " + x + " Hello", x + "-" + x, x + "\n" + x + "\n\n", "a " + x + "\u2011" + x, x + "\u65E5" + x, x + "\uD83D\uDE00" + x,
            new('\u0628', 150), new('\u05D0', 150), new('\u65E5', 150), new('A', 150), "x" + new string('\u0301', 150) + x, string.Concat(Enumerable.Repeat("AVTo", 50)),
            string.Concat(Enumerable.Repeat("x\u00AD", 100)), string.Concat(Enumerable.Repeat("\u0628\u00AD\u0644\u00AD\u0627\u064E\u00AD", 40)), string.Concat(Enumerable.Repeat("e\u00AD\u0301\u00AD\u200D", 40)), string.Concat(Enumerable.Repeat("\uD83D\u00AD\uDE00", 50)), new string('x', 31) + "\uD83D\uDE00" + x, new string('x', 31) + "\uD83D" + x,
            new string('x', 31) + "e\u0301\u0301" + x, new string('\u2060', 100) + x, x + "\u00A0 )" + x, new string('\u0628', 40) + "1234567890" + x, "\u202E" + x,
        ];
        double[] sizes = [10, 0, -0.0, -3, 1e300, double.MaxValue, double.Epsilon, double.PositiveInfinity, double.NaN];
        double[] widths = [80, 12, 400, 0, -0.0, -1, 1e9, double.MaxValue, double.Epsilon, double.PositiveInfinity, double.NegativeInfinity, double.NaN];
        var font = PdfFont.Load(TestHarness.RepositoryPaths.Fonts / fontPath);
        foreach (var text in texts)
        {
            foreach (var size in sizes)
            {
                foreach (var width in widths)
                {
                    foreach (var hyphenate in (bool[])[false, true])
                    {
                        Assert.Equal(Wrap(text, font, size, width, hyphenate, useCharacterWidths: true, usePrefixes: false), Wrap(text, font, size, width, hyphenate, useCharacterWidths: true));
                    }
                }
            }
        }
    }

    [Fact]
    public void TheStartOfATextWiderThanTwoLinesDoesNotFit()
    {
        // A ligature of 40 letters, as wide as one: the start of the text is wider than the text
        var font = PdfFont.FromFace(CreateFontWithLigature('x', 40));
        var text = new string('x', 40);
        Assert.Equal(font.GetTextWidth("x", 10), font.GetTextWidth(text, 10));

        // 32 letters are measured first: they take more than 2 lines
        Assert.Equal([new PdfTextWrapper.Line(text, 0, EndsParagraph: true)], PdfTextWrapper.Wrap(text, font, 10, 80, hyphenator: null, useCharacterWidths: true, usePrefixes: false));
        Assert.Equal(["xxxxxxxxxxxxxxx", "xxxxxxxxxxxxxxx", "xxxxxxxxxx"], PdfTextWrapper.Wrap(text, font, 10, 80).Select(line => line.Text));

        // They do not
        Assert.Equal([new PdfTextWrapper.Line(text, 0, EndsParagraph: true)], PdfTextWrapper.Wrap(text, font, 10, 100));
    }

    private static FontFace CreateFontWithLigature(char character, int count)
    {
        var face = LoadNotoSans();
        var glyph = face.MapCodePoint(character);
        var tables = new SortedDictionary<uint, byte[]>();
        foreach (var tag in (string[])["OS/2", "cmap", "glyf", "head", "hhea", "hmtx", "loca", "maxp", "name", "post"])
        {
            var value = ShapingFeature.ToTag(tag);
            Assert.True(face.TryGetTable(value, out var table));
            tables[value] = table.ToArray();
        }

        // OpenType specification, "GSUB": the default script with the feature liga, which has one ligature substitution
        var data = new List<byte>();
        void Add(params int[] values)
        {
            foreach (var value in values)
            {
                data.AddRange([(byte)(value >> 8), (byte)value]);
            }
        }

        Add(1, 0, 10, 30, 44);
        Add(1, ('D' << 8) | 'F', ('L' << 8) | 'T', 8, 4, 0, 0, 0xFFFF, 1, 0);
        Add(1, ('l' << 8) | 'i', ('g' << 8) | 'a', 8, 0, 1, 0);
        Add(1, 4, 4, 0, 1, 8);
        Add(1, 8, 1, 14);
        Add(1, 1, glyph);
        Add(1, 4, glyph, count);
        Add([.. Enumerable.Repeat(glyph, count - 1)]);
        tables[ShapingFeature.ToTag("GSUB")] = [.. data];
        return FontLoader.Load(FontSubsetter.WriteSfnt(0x00010000, tables), face.Data.Environment)[0];
    }

    private static FontFace LoadNotoSans() => FontLoader.Load(File.ReadAllBytes(TestHarness.RepositoryPaths.Fonts / "noto-sans/NotoSans-Regular.subset.ttf"), new PooledFontEnvironment(FontResourceLimits.Default, 64 * 1024 * 1024))[0];

    [Theory]
    [InlineData("")]
    [InlineData("one two three four five six seven")]
    [InlineData("one\n\ntwo three four\n\n")]
    [InlineData("\n\n\n")]
    [InlineData("xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx\nxxxxxxxxxxxxxxxxxxxxxxxxxxx   ")]
    public void TheFirstLinesDoNotDependOnTheNumberOfLines(string text)
    {
        PdfFont[] fonts = [PdfFont.FromFace(LoadNotoSans()), PdfFont.GetStandardFont(PdfStandardFont.Helvetica)];
        foreach (var font in fonts)
        {
            foreach (var width in (double[])[0, 20, 45, 1000])
            {
                var lines = PdfTextWrapper.Wrap(text, font, 10, width);
                for (var count = 0; count <= lines.Count + 1; count++)
                {
                    var first = PdfTextWrapper.Wrap(text, font, 10, width, hyphenator: null, useCharacterWidths: true, usePrefixes: true, maxLines: count);
                    Assert.Equal(lines.Take(count), first.Take(count));
                }
            }
        }
    }

    /// <summary>Gets the lines, the words the hyphenator receives and the message of the error.</summary>
    private static string Wrap(string text, PdfFont font, double fontSize, double width, bool hyphenate, bool useCharacterWidths, bool usePrefixes = true)
    {
        var result = new StringBuilder();
        var hyphenator = hyphenate ? new RecordingHyphenator(result) : null;
        try
        {
            result.AppendJoin('\n', PdfTextWrapper.Wrap(text, font, fontSize, width, hyphenator, useCharacterWidths, usePrefixes));
        }
        catch (ArgumentException ex)
        {
            result.Append(ex.Message);
        }

        return result.ToString();
    }

    private sealed class RecordingHyphenator(StringBuilder words) : IPdfHyphenator
    {
        public int Hyphenate(ReadOnlySpan<char> word, Span<int> breakPositions)
        {
            words.Append(word).Append('/');
            Assert.HasCount(word.Length, breakPositions);
            Assert.True(breakPositions.IndexOfAnyExcept(0) < 0);
            breakPositions.Fill(word.Length - 1);
            breakPositions[0] = word.Length / 2;
            return (word.Length + 1) / 2;
        }
    }

    [Fact]
    public void TextBoxBreaksBetweenIdeographs()
    {
        var font = PdfFont.Load(File.ReadAllBytes(TestHarness.RepositoryPaths.Fonts / "noto-sans-cjk" / "NotoSansCJKjp-Regular.subset.otf"));
        var document = new PdfDocument();
        var builder = document.Pages.Add(PdfSize.A5).CreateContentBuilder();

        // The glyphs are 10 points wide: two per line, but the ideographic full stop cannot start a line
        builder.DrawTextBox("\u65E5\u672C\u8A9E\u306E\u30C6\u30AD\u30B9\u30C8\u3002", font, 10, new PdfRectangle(20, 100, 45, 500));

        var lines = PdfDocument.Open(document.ToByteArray()).Pages[0].ExtractTextLayout().Lines.Select(line => line.Text).ToArray();
        Assert.Equal(["\u65E5\u672C", "\u8A9E\u306E", "\u30C6\u30AD", "\u30B9", "\u30C8\u3002"], lines);
    }

    [Fact]
    public void TableColumnWidths()
    {
        var table = new PdfTable(
            new PdfTableColumn(PdfTableColumnWidth.Fixed(100)),
            new PdfTableColumn(PdfTableColumnWidth.Relative()),
            new PdfTableColumn(PdfTableColumnWidth.Relative(3)),
            new PdfTableColumn())
        {
            Font = PdfFont.GetStandardFont(PdfStandardFont.Courier),
        };
        table.AddRow("a", "b", "c", "abc");

        // The automatic column is as wide as "abc" (18 points) and the padding (2 x 4); the relative columns share the 374 points left
        Assert.Equal([100, 93.5, 280.5, 26], table.GetColumnWidths(500));
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void TheTextOfAutomaticColumnsIsNotWrapped()
    {
        PdfFont[] fonts = [PdfFont.GetStandardFont(PdfStandardFont.Helvetica), PdfFont.FromFace(LoadNotoSans())];
        foreach (var font in fonts)
        {
            var characters = Enumerable.Range('0', 'z' - '0' + 1).Select(c => (char)c).Where(c => char.IsLetterOrDigit(c) && font.CanEncode(c.ToString())).ToArray();
            Assert.HasCountGreaterThanOrEqual(5, characters);
            var random = new Random(7551);
            for (var i = 0; i < 1500; i++)
            {
                var columnCount = random.Next(1, 7);
                var table = new PdfTable { Font = font, FontSize = 6 + (random.NextDouble() * 8), CellPadding = random.NextDouble() * 6 };
                for (var column = 0; column < columnCount; column++)
                {
                    table.Columns.Add(new PdfTableColumn(PdfTableColumnWidth.Auto));
                }

                var texts = Enumerable.Range(0, columnCount).Select(_ => new string([.. Enumerable.Range(0, random.Next(2, 9)).Select(position => position is 3 or 5 ? " \u00AD-\u200B"[random.Next(4)] : characters[random.Next(characters.Length)])])).ToArray();
                if (random.Next(4) == 0)
                {
                    // The hyphen of a soft hyphen is wider than the letter after it
                    texts[0] += "\u00AD" + characters[random.Next(characters.Length)];
                }

                table.AddRow(texts);
                var spanning = new PdfTableRow();
                spanning.Cells.Add(new PdfTableCell(texts[0]) { ColumnSpan = columnCount });
                table.Rows.Add(spanning);

                var builder = new PdfDocument().Pages.Add(PdfSize.A4).CreateContentBuilder();
                var result = builder.DrawTable(table, new PdfRectangle(50 + random.NextDouble(), 50, 580, 800));
                var height = 2 * (((font.Ascent - font.Descent) * table.FontSize / 1000) + (2 * table.CellPadding));
                Assert.Equal(800 - height, result.Bottom, tolerance: 1e-6);
            }
        }
    }

    [Fact]
    public void TableAutomaticColumnsShrinkDownToTheirWidestWord()
    {
        var table = new PdfTable(new PdfTableColumn(), new PdfTableColumn()) { Font = PdfFont.GetStandardFont(PdfStandardFont.Courier) };
        table.AddRow("aaaa bbbb", "cccc dddd");

        // Widest paragraph 54 + 8, widest word 24 + 8: the 36 points over the minimum are shared in proportion
        Assert.Equal([50, 50], table.GetColumnWidths(100));
        Assert.Equal([62, 62], table.GetColumnWidths(500));
        Assert.Equal([10, 10], table.GetColumnWidths(20));
    }

    [Fact]
    public void TableCellsArePlacedInTheirColumns()
    {
        var document = new PdfDocument();
        var builder = document.Pages.Add(PdfSize.A4).CreateContentBuilder();
        var table = new PdfTable(
            new PdfTableColumn(PdfTableColumnWidth.Fixed(100)),
            new PdfTableColumn(PdfTableColumnWidth.Fixed(100), PdfTextAlignment.Center),
            new PdfTableColumn(PdfTableColumnWidth.Fixed(100), PdfTextAlignment.Right))
        {
            Font = PdfFont.GetStandardFont(PdfStandardFont.Courier),
        };
        table.AddRow("one", "two", "abc");
        table.AddRow("wide").Cells[0].ColumnSpan = 3;

        var result = builder.DrawTable(table, new PdfRectangle(50, 100, 400, 700));

        // A row is the height of a line (ascent 6.29 + descent 1.57) and the padding (2 x 4)
        Assert.True(result.IsComplete);
        Assert.Equal(2, result.RowCount);
        Assert.Equal(700 - (2 * 15.86), result.Bottom, 6);
        var words = PdfDocument.Open(document.ToByteArray()).Pages[0].ExtractTextLayout().Lines.SelectMany(line => line.Words).ToDictionary(word => word.Text, word => word.Bounds.Left, StringComparer.Ordinal);
        Assert.Equal(54, words["one"], 3);
        Assert.Equal(150 + 50 - 9, words["two"], 3);
        Assert.Equal(350 - 4 - 18, words["abc"], 3);
        Assert.Equal(54, words["wide"], 3);
    }

    [Fact]
    public void TableRowsContinueOnTheNextPagesWithTheirHeader()
    {
        var document = new PdfDocument();
        var table = new PdfTable(new PdfTableColumn(PdfTableColumnWidth.Fixed(100)), new PdfTableColumn(PdfTableColumnWidth.Relative()))
        {
            Font = PdfFont.GetStandardFont(PdfStandardFont.Courier),
            CellPadding = 2,
        };
        table.AddHeaderRow("Header", "Value");
        for (var i = 0; i < 30; i++)
        {
            table.AddRow("Row" + i.ToString(CultureInfo.InvariantCulture), "x");
        }

        // A row is 7.86 + 4 points high: 8 rows fit in 100 points, the header and 7 rows
        var area = new PdfRectangle(50, 600, 300, 700);
        var result = document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawTable(table, area);
        var rowCounts = new List<int> { result.RowCount };
        while (!result.IsComplete)
        {
            result = document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawTable(table, area, result);
            rowCounts.Add(result.RowCount);
        }

        Assert.Equal([8, 7, 7, 7, 2], rowCounts);
        var reloaded = PdfDocument.Open(document.ToByteArray());
        Assert.Equal(5, reloaded.Pages.Count);
        var rows = new List<string>();
        foreach (var page in reloaded.Pages)
        {
            var lines = page.ExtractTextLayout().Lines;
            Assert.Equal("Header", lines[0].Words[0].Text);
            Assert.Equal(700 - 2 - 6.29, lines[0].Words[0].Glyphs[0].Origin.Y, 3);
            rows.AddRange(lines.Skip(1).Select(line => line.Words[0].Text));
        }

        Assert.Equal(Enumerable.Range(0, 30).Select(i => "Row" + i.ToString(CultureInfo.InvariantCulture)), rows);
    }

    [Fact]
    public void TableRowTallerThanThePageIsSplit()
    {
        var document = new PdfDocument();
        var table = new PdfTable(new PdfTableColumn(PdfTableColumnWidth.Fixed(60)), new PdfTableColumn(PdfTableColumnWidth.Fixed(60)))
        {
            Font = PdfFont.GetStandardFont(PdfStandardFont.Courier),
            CellPadding = 0,
        };
        table.AddRow(string.Join(' ', Enumerable.Repeat("word", 20)), "short");

        // 10 lines of "word word" 12 points apart; 4 fit in 50 points (7.86 + 3 x 12)
        var area = new PdfRectangle(0, 650, 120, 700);
        var result = document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawTable(table, area);
        Assert.False(result.IsComplete);
        Assert.Equal(650, result.Bottom);
        while (!result.IsComplete)
        {
            result = document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawTable(table, area, result);
        }

        var reloaded = PdfDocument.Open(document.ToByteArray());
        Assert.Equal(3, reloaded.Pages.Count);
        Assert.Equal([8, 8, 4], reloaded.Pages.Select(page => page.ExtractText().Split((char[])[' ', '\n'], StringSplitOptions.RemoveEmptyEntries).Count(word => word == "word")));
        Assert.Contains("short", reloaded.Pages[0].ExtractText(), StringComparison.Ordinal);
        Assert.DoesNotContain("short", reloaded.Pages[1].ExtractText(), StringComparison.Ordinal);
    }

    [Fact]
    public void TableStartsOnTheNextPageWhenNoRowFits()
    {
        var document = new PdfDocument();
        var table = new PdfTable(new PdfTableColumn(PdfTableColumnWidth.Fixed(100)));
        table.AddHeaderRow("Header");
        table.AddRow("Row");

        // The header (9.25 + 8 points high) fits, not the row after it: nothing is drawn
        var page = document.Pages.Add(PdfSize.A4);
        var result = page.CreateContentBuilder().DrawTable(table, new PdfRectangle(0, 0, 100, 25));
        Assert.False(result.IsComplete);
        Assert.Equal(0, result.RowCount);
        Assert.Equal(25, result.Bottom);
        Assert.Empty(page.GetContentData());

        Assert.Throws<InvalidOperationException>(() => page.CreateContentBuilder().DrawTable(table, new PdfRectangle(0, 0, 100, 25), result));
        Assert.Throws<InvalidOperationException>(() => page.CreateContentBuilder().DrawTable(table, new PdfRectangle(0, 0, 100, 10)));

        result = page.CreateContentBuilder().DrawTable(table, new PdfRectangle(0, 0, 100, 500), result);
        Assert.True(result.IsComplete);
        Assert.Equal(2, result.RowCount);
        Assert.Throws<ArgumentException>(() => page.CreateContentBuilder().DrawTable(table, new PdfRectangle(0, 0, 100, 500), result));
    }

    [Fact]
    public void TableErrorsLeaveTheContentUnchanged()
    {
        var (page, builder) = Create();
        var table = new PdfTable(new PdfTableColumn(), new PdfTableColumn());
        table.AddRow("a", "b").AddCell("c");
        Assert.Throws<ArgumentException>(() => builder.DrawTable(table, new PdfRectangle(0, 0, 100, 100)));

        table.Rows.Clear();
        table.AddRow("\u4E2D");
        Assert.Throws<ArgumentException>(() => builder.DrawTable(table, new PdfRectangle(0, 0, 100, 100)));
        Assert.Throws<InvalidOperationException>(() => builder.DrawTable(new PdfTable(), new PdfRectangle(0, 0, 100, 100)));
        Assert.Empty(page.GetContentData());
    }

    [Fact]
    public void Example_Table()
    {
        using var directory = TemporaryDirectory.Create();
        var outputPath = directory / "invoice.pdf";

        #region Pdf_Table
        var document = new PdfDocument();
        var bold = PdfFont.GetStandardFont(PdfStandardFont.HelveticaBold);
        var table = new PdfTable(
            new PdfTableColumn(PdfTableColumnWidth.Relative()), // the rest of the width
            new PdfTableColumn(PdfTableColumnWidth.Auto, PdfTextAlignment.Right), // the width of the widest cell
            new PdfTableColumn(PdfTableColumnWidth.Fixed(80), PdfTextAlignment.Right))
        {
            FontSize = 10,
            CellPadding = 5,
            BorderColor = PdfColor.FromGray(0.6),
        };

        // The header rows are drawn again at the top of each page
        var header = table.AddHeaderRow("Description", "Quantity", "Amount");
        header.Font = bold;
        header.Background = PdfColor.FromGray(0.9);

        for (var i = 1; i <= 80; i++)
        {
            table.AddRow($"Item {i}: the text of a cell is broken into lines that fit the width of its column", "1", "10.00 €");
        }

        var total = table.AddRow("Total", "", "800.00 €");
        total.Font = bold;
        total.Cells[0].ColumnSpan = 2;
        total.Cells.RemoveAt(1);

        // Draw the rows that fit in the area of the page, then continue on new pages
        var area = new PdfRectangle(50, 50, PdfSize.A4.Width - 50, PdfSize.A4.Height - 50);
        var result = document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawTable(table, area);
        while (!result.IsComplete)
        {
            result = document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawTable(table, area, result);
        }

        document.Save(outputPath);
        #endregion

        var reloaded = PdfDocument.Open(outputPath);
        Assert.True(reloaded.Pages.Count > 1);
        Assert.All(reloaded.Pages, page => Assert.StartsWith("Description", page.ExtractText(), StringComparison.Ordinal));
        Assert.Contains("800.00 €", reloaded.Pages[^1].ExtractText(), StringComparison.Ordinal);
    }

    [Fact]
    public void Example_TextBoxHyphenation()
    {
        var document = new PdfDocument();
        var builder = document.Pages.Add(PdfSize.A5).CreateContentBuilder();
        var font = PdfFont.GetStandardFont(PdfStandardFont.TimesRoman);

        #region Pdf_TextBoxHyphenation
        // The hyphenation patterns of a language, in the format of TeX: Hyphenator.Load reads them from files
        var hyphenator = Hyphenator.Parse("hy3ph he2n hena4 hen5at 1na n2at 1tio 2io");
        var options = new PdfTextBoxOptions
        {
            Alignment = PdfTextAlignment.Justify,
            Hyphenator = new PdfPatternHyphenator(hyphenator),
        };

        // A word that does not fit at the end of a line is broken at a hyphenation point, and a hyphen is drawn
        builder.DrawTextBox("A narrow column needs hyphenation", font, 12, new PdfRectangle(50, 400, 180, 550), options);
        #endregion

        Assert.Contains("hy", PdfDocument.Open(document.ToByteArray()).Pages[0].ExtractText(), StringComparison.Ordinal);
    }

    [Fact]
    public void Example_TextBoxDictionaryHyphenation()
    {
        var document = new PdfDocument();
        var builder = document.Pages.Add(PdfSize.A5).CreateContentBuilder();
        var font = PdfFont.GetStandardFont(PdfStandardFont.TimesRoman);

        #region Pdf_TextBoxDictionaryHyphenation
        // The dictionary of the language, bundled in Meziantou.Framework.Unicode.Hyphenation
        var options = new PdfTextBoxOptions
        {
            Hyphenator = PdfPatternHyphenator.FromLanguage("en-US"),
        };

        builder.DrawTextBox("The documentation of internationalization", font, 12, new PdfRectangle(50, 400, 140, 550), options);
        #endregion

        var text = PdfDocument.Open(document.ToByteArray()).Pages[0].ExtractText();
        Assert.Contains("-\n", text, StringComparison.Ordinal);
        Assert.Null(PdfPatternHyphenator.FromLanguage("ja"));
        Assert.Same(PdfPatternHyphenator.FromLanguage("de-1996")!.Hyphenator, PdfPatternHyphenator.FromLanguage("de")!.Hyphenator);

        // The capitalized words are hyphenated in German, not in English
        var positions = new int[16];
        Assert.Equal(0, PdfPatternHyphenator.FromLanguage("en")!.Hyphenate("Documentation", positions));
        Assert.NotEqual(0, PdfPatternHyphenator.FromLanguage("en")!.Hyphenate("documentation", positions));
        Assert.NotEqual(0, PdfPatternHyphenator.FromLanguage("de")!.Hyphenate("Dokumentation", positions));
    }

    [Fact]
    public void HyphenatorOfALanguageThatTheApplicationRegisters()
    {
        // A language reserved for private use, which no other test hyphenates (ISO 639-2, qaa to qtz)
        var hyphenator = Hyphenator.Parse("a1b");
        Assert.Null(PdfPatternHyphenator.FromLanguage("qpd-FR"));
        HyphenatorRegistry.Default.Register("qpd", hyphenator);

        Assert.Same(hyphenator, PdfPatternHyphenator.FromLanguage("qpd-FR")!.Hyphenator);
        Assert.Equal(["qpd"], HyphenatorRegistry.Default.Languages);
    }

    private sealed class EveryLetterHyphenator : IPdfHyphenator
    {
        public int Hyphenate(ReadOnlySpan<char> word, Span<int> breakPositions)
        {
            var count = 0;
            for (var i = 1; i < word.Length; i++)
            {
                breakPositions[count++] = i;
            }

            return count;
        }
    }

    private sealed class EveryFourLettersHyphenator : IPdfHyphenator
    {
        public List<int> WordLengths { get; } = [];

        public int Hyphenate(ReadOnlySpan<char> word, Span<int> breakPositions)
        {
            WordLengths.Add(word.Length);
            var count = 0;
            for (var i = 4; i < word.Length; i += 4)
            {
                breakPositions[count++] = i;
            }

            return count;
        }
    }

    [Fact]
    public void AFailedOperatorLeavesTheContentUnchanged()
    {
        var (page, builder) = Create();
        Assert.Throws<ArgumentOutOfRangeException>(() => builder.SetDashPattern([1, -1]));
        Assert.Throws<ArgumentOutOfRangeException>(() => builder.SetDashPattern([double.NaN]));
        builder.BeginText().SetFont(PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 10);
        Assert.Throws<ArgumentException>(() => builder.ShowText(PdfTextSegment.FromText("ok"), PdfTextSegment.FromAdjustment(-100), PdfTextSegment.FromText("\u4E2D")));
        Assert.Throws<ArgumentException>(() => builder.ShowText("\u4E2D"));
        builder.ShowText(PdfTextSegment.FromText("A"), PdfTextSegment.FromAdjustment(-100), PdfTextSegment.FromText("B")).EndText();

        Assert.Equal("BT\n/F1 10 Tf\n[(A) -100 (B)] TJ\nET\n", Encoding.ASCII.GetString(page.GetContentData()));
    }

    [Fact]
    public void AnOperatorRefusedForANumberLeavesTheContentAndTheStateUnchanged()
    {
        var helvetica = PdfFont.GetStandardFont(PdfStandardFont.Helvetica);
        var embedded = PdfFont.Load(TestHarness.RepositoryPaths.Fonts / "noto-sans/NotoSans-Regular.subset.ttf");
        using var pixels = new Image<Rgba32>(1, 1);
        var image = PdfImage.FromImage(pixels);
        var table = new PdfTable(new PdfTableColumn(PdfTableColumnWidth.Relative()));
        table.AddRow("a b").Background = PdfColor.Black;

        // Each public method that takes numbers, with their count
        (string Name, int Count, Action<PdfContentBuilder, double[]> Call)[] operators =
        [
            ("Transform", 6, (b, n) => b.Transform(new PdfMatrix(n[0], n[1], n[2], n[3], n[4], n[5]))),
            ("Translate", 2, (b, n) => b.Translate(n[0], n[1])),
            ("Scale", 2, (b, n) => b.Scale(n[0], n[1])),
            ("Rotate", 1, (b, n) => b.Rotate(n[0])),
            ("SetLineWidth", 1, (b, n) => b.SetLineWidth(n[0])),
            ("SetMiterLimit", 1, (b, n) => b.SetMiterLimit(n[0])),
            ("SetDashPattern", 3, (b, n) => b.SetDashPattern([n[0], n[1]], n[2])),
            ("SetFlatness", 1, (b, n) => b.SetFlatness(n[0])),
            ("MoveTo", 2, (b, n) => b.MoveTo(n[0], n[1])),
            ("LineTo", 2, (b, n) => b.LineTo(n[0], n[1])),
            ("CurveTo", 6, (b, n) => b.CurveTo(n[0], n[1], n[2], n[3], n[4], n[5])),
            ("CurveToFromCurrentPoint", 4, (b, n) => b.CurveToFromCurrentPoint(n[0], n[1], n[2], n[3])),
            ("CurveToEndPoint", 4, (b, n) => b.CurveToEndPoint(n[0], n[1], n[2], n[3])),
            ("Rectangle", 4, (b, n) => b.Rectangle(n[0], n[1], n[2], n[3])),
            ("Rectangle(PdfRectangle)", 4, (b, n) => b.Rectangle(new PdfRectangle(n[0], n[1], n[2], n[3]))),
            ("Ellipse", 4, (b, n) => b.Ellipse(n[0], n[1], n[2], n[3])),
            ("Circle", 3, (b, n) => b.Circle(n[0], n[1], n[2])),
            ("SetStrokeGray", 1, (b, n) => b.SetStrokeGray(n[0])),
            ("SetFillGray", 1, (b, n) => b.SetFillGray(n[0])),
            ("SetStrokeRgb", 3, (b, n) => b.SetStrokeRgb(n[0], n[1], n[2])),
            ("SetFillRgb", 3, (b, n) => b.SetFillRgb(n[0], n[1], n[2])),
            ("SetStrokeCmyk", 4, (b, n) => b.SetStrokeCmyk(n[0], n[1], n[2], n[3])),
            ("SetFillCmyk", 4, (b, n) => b.SetFillCmyk(n[0], n[1], n[2], n[3])),
            ("SetStrokeColorComponents", 2, (b, n) => b.SetStrokeColorComponents(n[0], n[1])),
            ("SetFillColorComponents", 2, (b, n) => b.SetFillColorComponents(n[0], n[1])),
            ("SetFont", 1, (b, n) => b.SetFont(embedded, n[0])),
            ("SetCharacterSpacing", 1, (b, n) => b.SetCharacterSpacing(n[0])),
            ("SetWordSpacing", 1, (b, n) => b.SetWordSpacing(n[0])),
            ("SetHorizontalScaling", 1, (b, n) => b.SetHorizontalScaling(n[0])),
            ("SetTextLeading", 1, (b, n) => b.SetTextLeading(n[0])),
            ("SetTextRise", 1, (b, n) => b.SetTextRise(n[0])),
            ("DrawInvisibleText", 10, (b, n) => b.DrawInvisibleText([new PdfTextCluster("a", n[0], n[1], n[2])], n[3], new PdfMatrix(n[4], n[5], n[6], n[7], n[8], n[9]))),
            ("DrawText", 3, (b, n) => b.DrawText("x", helvetica, n[0], n[1], n[2])),
            ("DrawText(embedded)", 3, (b, n) => b.DrawText("x", embedded, n[0], n[1], n[2])),
            ("DrawTextBox", 2, (b, n) => b.DrawTextBox("a b", helvetica, n[0], new PdfRectangle(0, 0, 50, 5000), new PdfTextBoxOptions { LineHeight = n[1] })),
            ("DrawTextBox(rectangle)", 2, (b, n) => b.DrawTextBox("a b", helvetica, 1, new PdfRectangle(n[0], 0, n[1], 50), new PdfTextBoxOptions { Alignment = PdfTextAlignment.Right })),
            ("DrawImage", 4, (b, n) => b.DrawImage(image, n[0], n[1], n[2], n[3])),
            ("DrawTable", 2, (b, n) => b.DrawTable(table, new PdfRectangle(n[0], 0, 50 + n[1], 50))),
        ];
        (string Name, int Count, Action<PdfContentBuilder, double[]> Call)[] textOperators =
        [
            ("MoveTextPosition", 2, (b, n) => b.MoveTextPosition(n[0], n[1])),
            ("MoveTextPositionAndSetLeading", 2, (b, n) => b.MoveTextPositionAndSetLeading(n[0], n[1])),
            ("SetTextMatrix", 6, (b, n) => b.SetTextMatrix(new PdfMatrix(n[0], n[1], n[2], n[3], n[4], n[5]))),
            ("SetFont", 1, (b, n) => b.SetFont(embedded, n[0])),
            ("SetTextRise", 1, (b, n) => b.SetTextRise(n[0])),
            ("ShowText(fallback)", 1, (b, n) => b.ShowText("a", embedded, n[0], [helvetica])),
            ("ShowText(segments)", 1, (b, n) => b.ShowText(PdfTextSegment.FromText("a"), PdfTextSegment.FromAdjustment(n[0]))),
        ];
        (string Name, int Count, Action<PdfContentBuilder, double[]> Call)[] glyphOperators =
        [
            ("ShowGlyphs", 2, (b, n) => b.ShowGlyphs([new PdfGlyph(1, n[0], n[1])], "a")),
        ];

        foreach (var (isInText, font, group) in new[] { (false, helvetica, operators), (true, helvetica, textOperators), (true, embedded, glyphOperators) })
        {
            foreach (var (name, count, call) in group)
            {
                foreach (var value in (double[])[double.NaN, double.PositiveInfinity, double.NegativeInfinity])
                {
                    for (var i = 0; i < count; i++)
                    {
                        var (page, builder) = Create();
                        builder.SaveGraphicsState().SetFont(font, 10);
                        if (isInText)
                        {
                            builder.BeginText();
                        }

                        // The other numbers are valid for all the methods
                        var numbers = Enumerable.Repeat(1d, count).ToArray();
                        numbers[i] = value;
                        var content = page.GetContentData();

                        Assert.ThrowsAny<ArgumentException>(() => call(builder, numbers));

                        Assert.True(content.AsSpan().SequenceEqual(page.GetContentData()), $"{name} {i} {value}");
                        Assert.Equal((isInText, 1, 0), (builder.IsInTextObject, builder.GraphicsStateDepth, builder.MarkedContentDepth));

                        // The next operator is written alone, and the font is still the same
                        if (!isInText)
                        {
                            builder.BeginText();
                        }

                        builder.ShowTextOnNextLine("a").EndText().RestoreGraphicsState().Complete();
                        var next = Encoding.ASCII.GetString(page.GetContentData().AsSpan(content.Length));
                        var text = ReferenceEquals(font, helvetica) ? "(a) '\n" : next[next.IndexOf("T*", StringComparison.Ordinal)..next.IndexOf("ET", StringComparison.Ordinal)];
                        Assert.Equal((isInText ? "" : "BT\n") + text + "ET\nQ\n", next);
                    }
                }
            }
        }
    }

    [Fact]
    public void ACoordinateTooLargeLeavesTheContentUnchanged()
    {
        var embedded = PdfFont.Load(TestHarness.RepositoryPaths.Fonts / "noto-sans/NotoSans-Regular.subset.ttf");
        var (page, builder) = Create();

        Assert.Throws<ArgumentOutOfRangeException>(() => builder.Circle(double.MaxValue, 0, double.MaxValue));
        Assert.Throws<ArgumentOutOfRangeException>(() => builder.DrawInvisibleText([new PdfTextCluster("a", double.MaxValue, 0, 1)], 1, PdfMatrix.CreateScale(10, 1)));
        Assert.Empty(page.GetContentData());

        builder.BeginText().SetFont(embedded, 1e-300);
        var content = page.GetContentData();
        Assert.Throws<ArgumentOutOfRangeException>(() => builder.ShowGlyphs([new PdfGlyph(1, 1e10, 0)]));
        Assert.Equal(content, page.GetContentData());

        // The text of the cell is too wide: the background of the cell is not drawn either
        (page, builder) = Create();
        var table = new PdfTable(new PdfTableColumn(PdfTableColumnWidth.Relative(), PdfTextAlignment.Right)) { FontSize = double.MaxValue };
        table.AddRow("WW").Background = PdfColor.Black;
        Assert.Throws<ArgumentOutOfRangeException>(() => builder.DrawTable(table, new PdfRectangle(0, double.MinValue, 100, double.MaxValue)));
        Assert.Empty(page.GetContentData());
        Assert.False(builder.IsInTextObject);
    }

    [Fact]
    public void GlyphRunsOfDifferentLengths()
    {
        var font = (Fonts.EmbeddedPdfFont)PdfFont.Load(TestHarness.RepositoryPaths.Fonts / "noto-sans/NotoSans-Regular.subset.ttf");
        var a = font.Face.MapCodePoint('a');
        var (page, builder) = Create();
        string[] texts = [new string('a', 100), "a", "aa", "b", "ab", new string('a', 70)];
        for (var i = 0; i < texts.Length; i++)
        {
            // The glyph of 'a' also shows the text "b": it needs a replacement text
            builder.BeginText().SetFont(font, 10).SetTextMatrix(PdfMatrix.CreateTranslation(0, 700 - (i * 20)))
                .ShowGlyphs([.. Enumerable.Range(0, texts[i].Length).Select(index => new PdfGlyph(a, index * 6, 0))], texts[i])
                .EndText();
        }

        Assert.Equal(string.Join('\n', texts), page.ExtractText());
        var content = Encoding.ASCII.GetString(page.GetContentData());
        Assert.Equal(2, content.Split("/Span").Length - 1);
        Assert.Equal(texts.Sum(text => text.Length), content.Split(a.ToString("X4", CultureInfo.InvariantCulture)).Length - 1);
    }

    [Fact]
    public void MarkedContentOfTheStructureAndArtifacts()
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A4);
        var element = document.StructureTree.AddElement("My Type");
        page.CreateContentBuilder()
            .BeginStructureElement(element).EndMarkedContent()
            .BeginArtifact(PdfArtifactType.Pagination).EndMarkedContent()
            .BeginArtifact(PdfArtifactType.Layout).EndMarkedContent()
            .BeginArtifact(PdfArtifactType.Page).EndMarkedContent()
            .BeginArtifact(PdfArtifactType.Background).EndMarkedContent()
            .BeginStructureElement(element).EndMarkedContent();

        Assert.Equal(
            "/My#20Type <</MCID 0>> BDC\nEMC\n/Artifact <</Type /Pagination>> BDC\nEMC\n/Artifact <</Type /Layout>> BDC\nEMC\n/Artifact <</Type /Page>> BDC\nEMC\n/Artifact <</Type /Background>> BDC\nEMC\n/My#20Type <</MCID 1>> BDC\nEMC\n",
            Encoding.ASCII.GetString(page.GetContentData()));
    }

    [Fact]
    public void ContentOfPagesOfDifferentLengths()
    {
        // The buffer of a page has the length of the content of the page before it
        var document = new PdfDocument();
        int[] counts = [1, 5000, 3, 0, 40_000, 2, 600];
        foreach (var count in counts)
        {
            var builder = document.Pages.Add(PdfSize.A4).CreateContentBuilder();
            for (var i = 0; i < count; i++)
            {
                builder.LineTo(i, 1);
            }
        }

        var read = PdfDocument.Open(document.ToByteArray());
        for (var i = 0; i < counts.Length; i++)
        {
            var expected = string.Concat(Enumerable.Range(0, counts[i]).Select(index => string.Create(CultureInfo.InvariantCulture, $"{index} 1 l\n")));
            Assert.Equal(expected, Encoding.ASCII.GetString(document.Pages[i].GetContentData()));
            Assert.Equal(expected, Encoding.ASCII.GetString(read.Pages[i].GetContentData()));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(15)]
    [InlineData(30)]
    [InlineData(1000)]
    public void AWordIsNotHyphenatedInASurrogatePair(double width)
    {
        var font = PdfFont.Load(TestHarness.RepositoryPaths.Fonts / "noto-sans/NotoSans-Regular.subset.ttf");

        // The selectors have no glyph, and need none
        var text = string.Concat(Enumerable.Repeat("a\U000E0138", 4));
        Assert.True(PdfTextWrapper.CanShow(text + "-", 0, font));

        var lines = PdfTextWrapper.Wrap(text, font, 10, width, new EveryLetterHyphenator());

        Assert.All(lines, line => Assert.False(char.IsLowSurrogate(line.Text[0])));
        Assert.Equal(text, string.Concat(lines.Select(line => line.Text)).Replace("-", "", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(". \u0641\u00AD\u0640")]
    [InlineData("\u0641\u00AD\u0650\u0640")]
    public void AnAutomaticColumnHoldsTheLettersJoinedAroundASoftHyphen(string text)
    {
        // The letter before the soft hyphen has a wider form at the end of a line: the whole text still fits
        var font = PdfFont.Load(TestHarness.RepositoryPaths.Fonts / "noto-naskh-arabic/NotoNaskhArabic-Regular.subset.ttf");
        var (page, builder) = Create();
        var table = new PdfTable(new PdfTableColumn(PdfTableColumnWidth.Auto)) { Font = font, CellPadding = 0 };
        table.AddRow(text);

        var result = builder.DrawTable(table, new PdfRectangle(0, 0, 500, 500));

        Assert.Equal((font.Ascent - font.Descent) * 10 / 1000, 500 - result.Bottom, tolerance: 1e-6);
        Assert.Single(page.ExtractTextLayout().Lines);
    }

    [Fact]
    public void AnInfiniteRectangleHasRoomForAllTheText()
    {
        var (page, builder) = Create();
        builder.DrawTextBox("a b", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 10, new PdfRectangle(0, double.NegativeInfinity, double.PositiveInfinity, 100));

        Assert.Equal("a b", page.ExtractText());

        // A table starts at the top of its rectangle, which must be finite
        (page, builder) = Create();
        var table = new PdfTable(new PdfTableColumn(PdfTableColumnWidth.Relative()));
        table.AddRow("a b");
        Assert.Throws<ArgumentOutOfRangeException>(() => builder.DrawTable(table, new PdfRectangle(0, 0, 100, double.PositiveInfinity)));
        Assert.Empty(page.GetContentData());
        Assert.True(builder.DrawTable(table, new PdfRectangle(0, double.NegativeInfinity, 100, 100)).IsComplete);
        Assert.Equal("a b", page.ExtractText());
    }

    [Fact]
    public void ACompletedBuilderKeepsItsState()
    {
        var (page, builder) = Create();
        builder.Rectangle(0, 0, 1, 1).Fill().Complete();

        Assert.Throws<InvalidOperationException>(() => builder.SaveGraphicsState());
        Assert.Throws<InvalidOperationException>(() => builder.BeginText());
        Assert.Throws<InvalidOperationException>(() => builder.BeginMarkedContent("Span"));
        Assert.Throws<InvalidOperationException>(() => builder.BeginMarkedContent("Span", new PdfDictionary()));
        Assert.Equal((false, 0, 0), (builder.IsInTextObject, builder.GraphicsStateDepth, builder.MarkedContentDepth));
        Assert.Equal("0 0 1 1 re\nf\n", Encoding.ASCII.GetString(page.GetContentData()));
    }

    [Theory]
    [InlineData(1, 20)]
    [InlineData(2, 1024)]
    [InlineData(2, 1025)]
    [InlineData(128, 3)]
    [InlineData(129, 3)]
    [InlineData(500, 20)]
    public void ShowTextWritesManySegments(int count, int textLength)
    {
        var (page, builder) = Create();
        var segments = new PdfTextSegment[count];
        var expected = new string[count];
        for (var i = 0; i < count; i++)
        {
            if (i % 2 == 0)
            {
                // The parentheses and the euro sign (the byte 0x80 of WinAnsiEncoding) are escaped
                var text = new string((char)('a' + (i % 26)), textLength);
                segments[i] = text + "(\u20AC)";
                expected[i] = "(" + text + "\\(\\200\\))";
            }
            else
            {
                segments[i] = -i;
                expected[i] = (-i).ToString(CultureInfo.InvariantCulture);
            }
        }

        builder.BeginText().SetFont(PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 10).ShowText(segments).EndText();

        Assert.Equal("BT\n/F1 10 Tf\n[" + string.Join(' ', expected) + "] TJ\nET\n", Encoding.Latin1.GetString(page.GetContentData()));
    }

    [Theory]
    [InlineData(10)]
    [InlineData(2000)]
    public void ShowTextWithAMissingGlyphInTheLastSegmentLeavesTheContentUnchanged(int textLength)
    {
        var (page, builder) = Create();
        var segments = Enumerable.Repeat<PdfTextSegment>(new string('a', textLength), 150).Append("\u4E2D").ToArray();
        builder.BeginText().SetFont(PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 10);

        Assert.Throws<ArgumentException>(() => builder.ShowText(segments));
        builder.ShowText([]).EndText();

        Assert.Equal("BT\n/F1 10 Tf\n[] TJ\nET\n", Encoding.ASCII.GetString(page.GetContentData()));
    }

    [Fact]
    public void CompleteChecksThatTheContentIsBalanced()
    {
        var (_, builder) = Create();
        Assert.Equal(0, builder.MarkedContentDepth);
        Assert.False(builder.IsInTextObject);

        builder.SaveGraphicsState().BeginMarkedContent("Span").BeginText();
        Assert.True(builder.IsInTextObject);
        Assert.Equal(1, builder.MarkedContentDepth);
        Assert.Contains("text object", Assert.Throws<InvalidOperationException>(builder.Complete).Message, StringComparison.Ordinal);
        builder.EndText();
        Assert.Contains("graphics state", Assert.Throws<InvalidOperationException>(builder.Complete).Message, StringComparison.Ordinal);
        builder.RestoreGraphicsState();
        Assert.Contains("marked-content", Assert.Throws<InvalidOperationException>(builder.Complete).Message, StringComparison.Ordinal);
        builder.EndMarkedContent();
        builder.Complete();
        builder.Complete();

        // A completed builder does not write anymore, and the unmatched closes are refused
        Assert.Throws<InvalidOperationException>(() => builder.Rectangle(0, 0, 1, 1));
        Assert.Throws<InvalidOperationException>(() => builder.AppendRawContent("n"u8));
        var (_, other) = Create();
        Assert.Throws<InvalidOperationException>(() => other.RestoreGraphicsState());
        Assert.Throws<InvalidOperationException>(() => other.EndText());
        Assert.Throws<InvalidOperationException>(() => other.EndMarkedContent());
    }

    [Fact]
    public void BuildersOfAPageAreCheckedOneByOne()
    {
        var (page, first) = Create();
        first.SaveGraphicsState().Translate(10, 10);
        var second = page.CreateContentBuilder().Rectangle(0, 0, 1, 1).Fill();

        second.Complete();
        Assert.Throws<InvalidOperationException>(first.Complete);
        first.RestoreGraphicsState().Complete();
    }

    [Fact]
    public void ResourcesAreNamedOnceWithManyResources()
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A4);
        var builder = page.CreateContentBuilder();
        var forms = Enumerable.Range(0, 300).Select(_ => document.CreateForm(new PdfRectangle(0, 0, 1, 1))).ToList();
        foreach (var form in forms)
        {
            builder.DrawForm(form);
        }

        foreach (var form in forms)
        {
            builder.DrawForm(form);
        }

        var xobjects = page.Resources!.Get<PdfDictionary>(PdfNames.XObject)!;
        Assert.HasCount(300, xobjects);
        Assert.Equal(forms[299].Reference, xobjects[PdfName.Create("Fm300")]);

        // A change of the dictionary outside the builder is seen: the name it took is not given again
        xobjects[PdfName.Create("Fm301")] = forms[0].Reference;
        xobjects.Remove(PdfName.Create("Fm1"));
        var extra = document.CreateForm(new PdfRectangle(0, 0, 1, 1));
        builder.DrawForm(extra).DrawForm(forms[0]);
        Assert.Equal(extra.Reference, xobjects[PdfName.Create("Fm1")]);
        Assert.HasCount(301, xobjects);
        Assert.EndsWith("/Fm1 Do\n/Fm301 Do\n", Encoding.ASCII.GetString(page.GetContentData()), StringComparison.Ordinal);
    }

    [Fact]
    public void Example_DrawingMethods()
    {
        using var directory = TemporaryDirectory.Create();
        DrawShapes(directory / "shapes.pdf");
        DrawLineStyles(directory / "lines.pdf");
        DrawTransformations(directory / "transformations.pdf");
        DrawGradients(directory / "gradients.pdf");
        DrawPatterns(directory / "patterns.pdf");
        DrawReusableContent(directory / "forms.pdf");
        DrawTransparency(directory / "transparency.pdf");

        Assert.Equal(new PdfRectangle(0, 0, 300, 150), PdfDocument.Open(directory / "shapes.pdf").Pages[0].MediaBox);
        Assert.Contains("[0 10] 0 d", Encoding.ASCII.GetString(PdfDocument.Open(directory / "lines.pdf").Pages[0].GetContentData()), StringComparison.Ordinal);
        Assert.Equal("PDF", PdfDocument.Open(directory / "patterns.pdf").Pages[0].ExtractText());

        // The form is written once, and painted five times
        var forms = PdfDocument.Open(directory / "forms.pdf");
        Assert.Single(forms.Pages[0].Resources!.Get<PdfDictionary>(PdfNames.XObject)!.Keys);
        Assert.Equal(5, Encoding.ASCII.GetString(forms.Pages[0].GetContentData()).Split(" Do").Length - 1);
    }

#pragma warning disable xUnit1013 // An example of the documentation, called by DocumentationImageTests
    #region Pdf_DrawShapes
    public static void DrawShapes(string outputPath)
    {
        var document = new PdfDocument();
        document.Pages.Add(new PdfSize(300, 150)).CreateContentBuilder()
            // Filled shapes: set the fill color, build the path, then fill it
            .SetFillRgb(0.27, 0.51, 0.71).Rectangle(15, 80, 55, 55).Fill()
            .SetFillColor(PdfColor.FromRgb24(46, 139, 87)).Circle(112, 107.5, 27.5).Fill()
            .SetFillCmyk(0, 0.2, 0.9, 0).Ellipse(185, 107.5, 35, 22).Fill()
            .SetFillRgb(0.86, 0.08, 0.24).MoveTo(235, 80).LineTo(285, 80).LineTo(260, 135).ClosePath().Fill()

            // Outlines: set the stroke color and the line width, build the path, then stroke it
            .SetStrokeGray(0.3).SetLineWidth(3)
            .Rectangle(15, 15, 55, 50).Stroke()
            .MoveTo(85, 20).CurveTo(100, 75, 125, -15, 140, 60).Stroke() // a cubic Bézier curve

            // Both: fill, then stroke the same path
            .SetFillRgb(1, 0.85, 0.4).Rectangle(160, 15, 50, 50).FillAndStroke()

            // Two squares, one inside the other: with the even-odd rule, the inner one is a hole
            .SetFillRgb(0.58, 0.44, 0.86).Rectangle(230, 15, 55, 50).Rectangle(245, 27.5, 25, 25).Fill(PdfFillRule.EvenOdd);

        document.Save(outputPath);
    }
    #endregion
#pragma warning restore xUnit1013

#pragma warning disable xUnit1013 // An example of the documentation, called by DocumentationImageTests
    #region Pdf_DrawLineStyles
    public static void DrawLineStyles(string outputPath)
    {
        var document = new PdfDocument();
        var builder = document.Pages.Add(new PdfSize(300, 150)).CreateContentBuilder().SetStrokeRgb(0.2, 0.3, 0.5);

        // Caps: the ends of the lines, butt (the default), round and projecting square
        builder.SetLineWidth(10)
            .SetLineCap(PdfLineCap.Butt).MoveTo(25, 125).LineTo(105, 125).Stroke()
            .SetLineCap(PdfLineCap.Round).MoveTo(25, 100).LineTo(105, 100).Stroke()
            .SetLineCap(PdfLineCap.ProjectingSquare).MoveTo(25, 75).LineTo(105, 75).Stroke();

        // Joins: the corners, miter (the default), round and bevel
        builder.SetLineCap(PdfLineCap.Butt)
            .SetLineJoin(PdfLineJoin.Miter).MoveTo(135, 70).LineTo(155, 125).LineTo(175, 70).Stroke()
            .SetLineJoin(PdfLineJoin.Round).MoveTo(190, 70).LineTo(210, 125).LineTo(230, 70).Stroke()
            .SetLineJoin(PdfLineJoin.Bevel).MoveTo(245, 70).LineTo(265, 125).LineTo(285, 70).Stroke();

        // Dashes: 12 points drawn, 6 skipped; then dashes of length 0 with round caps, which are dots
        builder.SetLineWidth(3).SetDashPattern([12, 6]).MoveTo(25, 40).LineTo(285, 40).Stroke()
            .SetLineWidth(5).SetLineCap(PdfLineCap.Round).SetDashPattern([0, 10]).MoveTo(25, 20).LineTo(285, 20).Stroke()
            .SetDashPattern([]); // solid lines again

        document.Save(outputPath);
    }
    #endregion
#pragma warning restore xUnit1013

#pragma warning disable xUnit1013 // An example of the documentation, called by DocumentationImageTests
    #region Pdf_DrawTransformations
    public static void DrawTransformations(string outputPath)
    {
        var document = new PdfDocument();
        var builder = document.Pages.Add(new PdfSize(300, 150)).CreateContentBuilder();

        // The same square, turned around the center of the left half: move the origin there, then rotate the axes
        for (var i = 0; i < 6; i++)
        {
            builder.SaveGraphicsState()
                .Translate(75, 75)
                .Rotate(i * 15) // degrees, counterclockwise
                .SetStrokeRgb(0.1, 0.25 + (i * 0.12), 0.6).SetLineWidth(2)
                .Rectangle(-40, -40, 80, 80).Stroke()
                .RestoreGraphicsState(); // back to the coordinates of the page
        }

        // Clipping: stripes painted through a circle
        builder.SaveGraphicsState()
            .Circle(225, 75, 55).Clip().EndPath()
            .SetFillRgb(0.95, 0.6, 0.1);
        for (var x = 165; x < 285; x += 20)
        {
            builder.Rectangle(x, 0, 10, 150);
        }

        builder.Fill()
            .RestoreGraphicsState() // removes the clip
            .SetStrokeGray(0.3).SetLineWidth(1.5).Circle(225, 75, 55).Stroke();

        document.Save(outputPath);
    }
    #endregion
#pragma warning restore xUnit1013

#pragma warning disable xUnit1013 // An example of the documentation, called by DocumentationImageTests
    #region Pdf_DrawGradients
    public static void DrawGradients(string outputPath)
    {
        var document = new PdfDocument();
        var builder = document.Pages.Add(new PdfSize(300, 150)).CreateContentBuilder();

        // An axial gradient: the colors change along a line, from x = 15 to x = 135, with three stops
        var sunset = PdfShading.Axial(PdfDeviceColorSpace.Rgb, 15, 0, 135, 0, PdfFunction.Gradient(
            (0, PdfColor.FromRgb(0.98, 0.8, 0.2)),
            (0.5, PdfColor.FromRgb(0.95, 0.35, 0.3)),
            (1, PdfColor.FromRgb(0.35, 0.15, 0.5))));

        // A shading paints the whole clipping region: clip to the rectangle first
        builder.SaveGraphicsState()
            .Rectangle(15, 15, 120, 120).Clip().EndPath()
            .PaintShading(sunset)
            .RestoreGraphicsState();

        // A radial gradient: from a small circle of light to the edge of the sphere
        var sphere = PdfShading.Radial(PdfDeviceColorSpace.Rgb, 205, 95, 5, 225, 75, 60,
            PdfFunction.Gradient((0, PdfColor.FromRgb(1, 1, 1)), (1, PdfColor.FromRgb(0.1, 0.35, 0.75))));
        builder.SaveGraphicsState()
            .Circle(225, 75, 60).Clip().EndPath()
            .PaintShading(sphere)
            .RestoreGraphicsState();

        document.Save(outputPath);
    }
    #endregion
#pragma warning restore xUnit1013

#pragma warning disable xUnit1013 // An example of the documentation, called by DocumentationImageTests
    #region Pdf_DrawPatterns
    public static void DrawPatterns(string outputPath)
    {
        var document = new PdfDocument();
        var builder = document.Pages.Add(new PdfSize(300, 150)).CreateContentBuilder();

        // A colored tiling pattern: a cell of 20 by 20 points with its own colors, repeated every 20 points
        var checkerboard = document.CreateTilingPattern(new PdfRectangle(0, 0, 20, 20), 20, 20);
        checkerboard.CreateContentBuilder()
            .SetFillRgb(0.85, 0.9, 1).Rectangle(0, 0, 20, 20).Fill()
            .SetFillRgb(0.3, 0.45, 0.75).Rectangle(0, 0, 10, 10).Rectangle(10, 10, 10, 10).Fill();
        builder.SetFillPattern(checkerboard).Rectangle(15, 15, 80, 120).Fill();

        // An uncolored tiling pattern: a shape without colors, painted with the color given when it is used.
        // The matrix of the pattern turns its stripes by 45 degrees.
        var stripes = document.CreateTilingPattern(new PdfRectangle(0, 0, 8, 8), 8, 8, isColored: false, matrix: PdfMatrix.CreateRotation(45));
        stripes.CreateContentBuilder().Rectangle(0, 0, 8, 3).Fill();
        builder.SetFillPattern(stripes, PdfColor.FromRgb(0.8, 0.2, 0.2)).Rectangle(110, 80, 80, 55).Fill()
            .SetFillPattern(stripes, PdfColor.FromRgb(0.2, 0.6, 0.3)).Rectangle(110, 15, 80, 55).Fill();

        // A shading pattern: a gradient used as a color, here to fill text
        var gradient = new PdfShadingPattern(PdfShading.Axial(PdfDeviceColorSpace.Rgb, 0, 50, 0, 100,
            PdfFunction.Gradient((0, PdfColor.FromRgb(0.1, 0.3, 0.8)), (1, PdfColor.FromRgb(0.9, 0.2, 0.5)))));
        builder.SetFillPattern(gradient).DrawText("PDF", PdfFont.GetStandardFont(PdfStandardFont.HelveticaBold), 40, 205, 60);

        document.Save(outputPath);
    }
    #endregion
#pragma warning restore xUnit1013

#pragma warning disable xUnit1013 // An example of the documentation, called by DocumentationImageTests
    #region Pdf_DrawReusableContent
    public static void DrawReusableContent(string outputPath)
    {
        var document = new PdfDocument();
        var builder = document.Pages.Add(new PdfSize(300, 150)).CreateContentBuilder();

        // A form: content written once in the file, painted as many times as needed
        var star = document.CreateForm(new PdfRectangle(0, 0, 40, 40));
        star.CreateContentBuilder()
            .SetFillRgb(1, 0.75, 0.1).SetStrokeRgb(0.75, 0.45, 0).SetLineWidth(1.5).SetLineJoin(PdfLineJoin.Round)
            .MoveTo(20, 38).LineTo(25, 25).LineTo(38, 25).LineTo(27, 17).LineTo(31, 3)
            .LineTo(20, 11).LineTo(9, 3).LineTo(13, 17).LineTo(2, 25).LineTo(15, 25).ClosePath()
            .FillAndStroke();

        // Each copy is placed and sized by the transformation of the graphics state
        for (var i = 0; i < 5; i++)
        {
            var scale = 0.6 + (i * 0.2);
            builder.SaveGraphicsState()
                .Translate(15 + (i * 55), 20 + (i * 15))
                .Scale(scale, scale)
                .DrawForm(star)
                .RestoreGraphicsState();
        }

        document.Save(outputPath);
    }
    #endregion
#pragma warning restore xUnit1013

#pragma warning disable xUnit1013 // An example of the documentation, called by DocumentationImageTests
    #region Pdf_DrawTransparency
    public static void DrawTransparency(string outputPath)
    {
        var document = new PdfDocument();
        var builder = document.Pages.Add(new PdfSize(300, 200)).CreateContentBuilder();

        // Constant alpha: three disks at 60% opacity
        builder.SaveGraphicsState()
            .SetGraphicsState(new PdfExtGState { FillAlpha = 0.6 })
            .SetFillRgb(0.9, 0.2, 0.2).Circle(55, 140, 35).Fill()
            .SetFillRgb(0.2, 0.7, 0.3).Circle(95, 140, 35).Fill()
            .SetFillRgb(0.2, 0.4, 0.9).Circle(75, 105, 35).Fill()
            .RestoreGraphicsState();

        // A blend mode: the same disks, opaque, multiplied with the colors under them
        builder.SaveGraphicsState()
            .SetGraphicsState(new PdfExtGState { BlendMode = PdfBlendMode.Multiply })
            .SetFillRgb(1, 0.4, 0.4).Circle(205, 140, 35).Fill()
            .SetFillRgb(0.4, 1, 0.5).Circle(245, 140, 35).Fill()
            .SetFillRgb(0.4, 0.6, 1).Circle(225, 105, 35).Fill()
            .RestoreGraphicsState();

        // A soft mask: the luminosity of a gradient from white to black fades the band from opaque to transparent
        var fade = document.CreateForm(new PdfRectangle(0, 0, 300, 200), group: new PdfTransparencyGroup { ColorSpace = PdfDeviceColorSpace.Gray });
        fade.CreateContentBuilder().PaintShading(PdfShading.Axial(PdfDeviceColorSpace.Gray, 15, 0, 285, 0,
            PdfFunction.Exponential(PdfColor.FromGray(1), PdfColor.FromGray(0))));
        builder.SaveGraphicsState()
            .SetGraphicsState(new PdfExtGState { SoftMask = PdfSoftMask.FromLuminosity(fade) })
            .SetFillRgb(0.1, 0.3, 0.6).Rectangle(15, 20, 270, 40).Fill()
            .RestoreGraphicsState();

        document.Save(outputPath);
    }
    #endregion
#pragma warning restore xUnit1013

    [Fact]
    public void Example_DrawImage()
    {
        using var directory = TemporaryDirectory.Create();
        var imagePath = directory / "photo.png";
        using (var photo = new Image<Rgba32>(160, 120, new Rgba32(70, 130, 180)))
        {
            photo.Save(imagePath);
        }

        DrawImage(imagePath, directory / "image.pdf");

        var page = PdfDocument.Open(directory / "image.pdf").Pages[0];
        Assert.Single(page.Resources!.Get<PdfDictionary>(PdfNames.XObject)!.Keys);
    }

#pragma warning disable xUnit1013 // An example of the documentation, called by DocumentationImageTests
    #region Pdf_DrawImage
    public static void DrawImage(string imagePath, string outputPath)
    {
        // A JPEG file is embedded as it is; another format (PNG, WebP...) is decoded, with its transparency
        var image = PdfImage.Load(imagePath);

        var document = new PdfDocument();
        var builder = document.Pages.Add(new PdfSize(300, 150)).CreateContentBuilder()
            .SetFillRgb(0.9, 0.93, 0.97).Rectangle(0, 0, 300, 150).Fill();

        // The image is stretched to the rectangle it is drawn in: compute the width that keeps its aspect ratio
        var height = 120.0;
        var width = height * image.Width / image.Height;
        builder.DrawImage(image, 15, 15, width, height)
            .DrawImage(image, 30 + width, 15, width / 2, height / 2); // drawn again: the file stores it once

        document.Save(outputPath);
    }
    #endregion
#pragma warning restore xUnit1013

    [Fact]
    public void ALatticeMeshNeedsTwoRows()
    {
        Assert.Throws<ArgumentException>(() => PdfShading.LatticeMesh(PdfDeviceColorSpace.Gray, int.MaxValue, []));
        Assert.Throws<ArgumentException>(() => PdfShading.LatticeMesh(PdfDeviceColorSpace.Gray, 1 << 30, []));
    }

    [Fact]
    public void AShadingDoesNotChangeWithTheArrayOfItsDomain()
    {
        var domain = new double[] { 0, 1, 0, 1 };
        var shading = PdfShading.FunctionBased(PdfDeviceColorSpace.Gray, PdfFunction.PostScript("{ pop pop 0 }", [0, 1, 0, 1], [0, 1]), domain);
        domain[1] = 0.25;
        var document = new PdfDocument();

        var dictionary = Assert.IsType<PdfDictionary>(shading.GetReference(document).Resolve());

        Assert.Equal([0, 1, 0, 1], dictionary.Get<PdfArray>(PdfName.Create("Domain"))!.Select(item => ((PdfNumber)item).DoubleValue));
    }

    [Fact]
    public void ShadingsShareTheObjectOfTheirStitchingFunction()
    {
        var document = new PdfDocument();
        var function = PdfFunction.Gradient((0, PdfColor.Black), (0.3, PdfColor.White), (1, PdfColor.Black));
        var repeated = PdfFunction.Stitching([function, function], [0.5], [0, 1, 1, 0]);
        var name = PdfName.Create("Function");

        var first = (PdfDictionary)PdfShading.Axial(PdfDeviceColorSpace.Gray, 0, 0, 1, 0, function).GetReference(document).Resolve();
        var second = (PdfDictionary)PdfShading.Axial(PdfDeviceColorSpace.Gray, 0, 0, 2, 0, function).GetReference(document).Resolve();
        var third = (PdfDictionary)PdfShading.Axial(PdfDeviceColorSpace.Gray, 0, 0, 2, 0, repeated).GetReference(document).Resolve();

        var shared = first.Get<PdfDictionary>(name);
        Assert.NotNull(shared);
        Assert.Same(shared, second.Get<PdfDictionary>(name));
        var functions = third.Get<PdfDictionary>(name)!.Get<PdfArray>(PdfName.Create("Functions"))!;
        Assert.Same(shared, functions.GetResolved(0));
        Assert.Same(shared, functions.GetResolved(1));
    }

    [Theory]
    [InlineData(new[] { 0.25, 0.5 }, new[] { 0.25, 0.5 })]
    [InlineData(new[] { 0.3, 0.300000001, 0.300000002, 0.7 }, new[] { 0.3, 0.300001, 0.300002, 0.7 })]
    [InlineData(new[] { 0.000000001, 0.5, 0.9999999, 0.99999999 }, new[] { 0.000001, 0.5, 0.999998, 0.999999 })]
    public void TheBoundsOfTheFunctionsIncreaseInTheFile(double[] positions, double[] expected)
    {
        var function = PdfFunction.Gradient([(0, PdfColor.Black), .. positions.Select(position => (position, PdfColor.White)), (1, PdfColor.Black)]);
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().PaintShading(PdfShading.Axial(PdfDeviceColorSpace.Gray, 0, 0, 100, 0, function));

        var shadings = PdfDocument.Open(document.ToByteArray()).Pages[0].Resources!.Get<PdfDictionary>(PdfName.Create("Shading"))!;
        var bounds = shadings.Get<PdfDictionary>(Assert.Single(shadings.Keys))!.Get<PdfDictionary>(PdfName.Create("Function"))!.Get<PdfArray>(PdfName.Create("Bounds"))!;

        Assert.Equal(expected, bounds.Select(item => ((PdfNumber)item).DoubleValue));
    }

    [Theory]
    [InlineData(0.8, 0.2)]
    [InlineData(double.NaN, 1)]
    [InlineData(0, double.PositiveInfinity)]
    public void TheDomainsOfFunctionsAreInOrder(double start, double end)
    {
        Assert.Throws<ArgumentException>(() => PdfFunction.Gradient((start, PdfColor.Black), (end, PdfColor.White)));
        Assert.Throws<ArgumentException>(() => PdfFunction.Gradient((0, PdfColor.Black), (start, PdfColor.White), (end, PdfColor.Black)));
        Assert.Throws<ArgumentException>(() => PdfFunction.Stitching([PdfFunction.Exponential([0], [1])], [], default, start, end));
        Assert.Equal(1, PdfFunction.Gradient((0.2, PdfColor.Black), (0.8, PdfColor.White)).InputCount);
    }

    [Fact]
    public void ABlankLineOfATableIsContinued()
    {
        var table = new PdfTable(new PdfTableColumn(PdfTableColumnWidth.Fixed(100)), new PdfTableColumn(PdfTableColumnWidth.Fixed(100))) { CellPadding = 0 };
        table.AddRow("\n\nHello\n", "");
        var document = new PdfDocument();
        PdfTableDrawResult? result = null;
        var texts = new List<string>();
        do
        {
            Assert.HasCountLessThan(10, texts);
            var page = document.Pages.Add(PdfSize.A4);
            var builder = page.CreateContentBuilder();
            result = builder.DrawTable(table, new PdfRectangle(0, 0, 200, 12), result);
            builder.Complete();
            texts.Add(page.ExtractText());
        }
        while (!result.IsComplete);

        Assert.Equal(["", "", "Hello"], texts.Take(3));
        Assert.All(texts.Skip(3), text => Assert.Equal("", text));
    }
}
