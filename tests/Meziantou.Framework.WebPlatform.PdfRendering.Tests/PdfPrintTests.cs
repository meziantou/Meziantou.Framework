using System.Reflection;
using System.Runtime.Loader;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.Pdf;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.TestHarness;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Imaging;
using Meziantou.Framework.WebPlatform.Imaging.Tests;
using Meziantou.Framework.WebPlatform.Rendering;
using PdfRenderer = Meziantou.Framework.Pdf.Rendering.PdfRenderer;
using PdfRenderOptions = Meziantou.Framework.Pdf.Rendering.PdfRenderOptions;

namespace Meziantou.Framework.WebPlatform.PdfRendering.Tests;

/// <summary>The printing of the documents into PDF documents (<see cref="PdfPrintExtensions"/>).</summary>
public sealed class PdfPrintTests : IDisposable
{
    private const string PageStyle = "<style>@page { size: 200px 150px; margin: 0 }</style>";

    private readonly TestPages _pages = new();

    public void Dispose() => _pages.Dispose();

    public static TheoryData<string> RenderingCases => [.. RenderingDocuments.Keys];

    private static readonly Dictionary<string, string> RenderingDocuments = new(StringComparer.Ordinal)
    {
        ["backgrounds"] = """
            <div style='position: absolute; left: 10px; top: 10px; width: 60px; height: 40px; background: #3366cc'></div>
            <div style='position: absolute; left: 80px; top: 10px; width: 50px; height: 30px; border: 5px solid #cc3333; background: #ffcc00'></div>
            <div style='position: absolute; left: 10px; top: 70px; width: 60px; height: 40px; border-radius: 12px; background: #33aa55'></div>
            <div style='position: absolute; left: 90px; top: 70px; width: 60px; height: 40px; border: 4px dashed #000; border-radius: 8px'></div>
            """,
        ["gradients"] = """
            <div style='position: absolute; left: 10px; top: 10px; width: 80px; height: 50px; background: linear-gradient(90deg, red, blue)'></div>
            <div style='position: absolute; left: 100px; top: 10px; width: 80px; height: 50px; background: radial-gradient(circle, yellow, green)'></div>
            <div style='position: absolute; left: 10px; top: 80px; width: 80px; height: 50px; background: repeating-linear-gradient(45deg, #000 0 5px, #fff 5px 10px)'></div>
            <div style='position: absolute; left: 100px; top: 80px; width: 80px; height: 50px; background: #f0f; '><div style='height: 100%; background: linear-gradient(transparent, #00f)'></div></div>
            """,
        ["opacity"] = """
            <div style='position: absolute; left: 10px; top: 10px; width: 80px; height: 80px; background: blue; opacity: 0.5'>
              <div style='margin: 20px; height: 40px; background: red'></div>
            </div>
            <div style='position: absolute; left: 100px; top: 10px; width: 80px; height: 80px; background: #ffcc00'>
              <div style='margin: 20px; height: 40px; background: #3399ff; mix-blend-mode: multiply'></div>
            </div>
            <div style='position: absolute; left: 10px; top: 100px; width: 80px; height: 30px; background: rgba(0, 128, 0, 0.4)'></div>
            """,
        ["transforms"] = """
            <div style='position: absolute; left: 30px; top: 30px; width: 60px; height: 40px; background: #3366cc; transform: rotate(30deg)'></div>
            <div style='position: absolute; left: 120px; top: 50px; width: 40px; height: 40px; background: #cc3333; transform: scale(1.5, 0.5)'></div>
            """,
        ["text"] = """
            <div style='position: absolute; left: 10px; top: 10px; font: 20px/1 Ahem; color: #3366cc'>Hello</div>
            <div style='position: absolute; left: 10px; top: 50px; font: 10px/1 Ahem; color: red; text-decoration: underline'>Underlined text</div>
            <div style='position: absolute; left: 10px; top: 80px; font: 16px/1 Ahem; color: rgba(0, 0, 0, 0.5)'>Half</div>
            """,
        ["rows"] = """
            <style>
              table { position: absolute; left: 5px; top: 3px; border-collapse: collapse; font: 10px/1 Ahem; color: #3366cc }
              td { border: 1px solid #999; padding: 3px; height: 12px }
              tr:nth-child(even) td { background: #ffcc00 }
            </style>
            <table>
              <tr><td>a</td><td>b</td><td style='color: red'>c</td><td>d</td></tr>
              <tr><td>a</td><td>b</td><td>c</td><td>d</td></tr>
              <tr><td>a</td><td style='-webkit-text-stroke: 1px green'>b</td><td>c</td><td>d</td></tr>
              <tr><td>a</td><td style='border-radius: 4px; background: rgba(0, 128, 0, 0.4)'>b</td><td style='opacity: 0.5'>c</td><td>d</td></tr>
              <tr><td>a</td><td><div style='transform: rotate(20deg)'>b</div></td><td style='background: linear-gradient(red, blue)'>c</td><td>d</td></tr>
            </table>
            <p style='position: absolute; left: 105px; top: 3px; margin: 0; font: 10px/1.4 Ahem'>a <b>b</b> <i>c</i> <u>d</u> <s>e</s> a <b>b</b> <i>c</i> <u>d</u> <s>e</s></p>
            """,
        ["stroked text"] = """
            <svg width=200 height=150 style='display: block'>
              <radialGradient id=r gradientUnits=userSpaceOnUse spreadMethod=reflect cx=100 cy=30 r=20><stop offset=0 stop-color=red /><stop offset=1 stop-color=blue /></radialGradient>
              <linearGradient id=l gradientUnits=userSpaceOnUse x1=0 x2=200><stop offset=0 stop-color=green stop-opacity=0.5 /><stop offset=1 stop-color=blue /></linearGradient>
              <text x=90 y=40 font-family=Ahem font-size=20 fill=none stroke='url(#r)' stroke-width=40 stroke-linejoin=round>H</text>
              <text x=90 y=118 font-family=Ahem font-size=20 fill=none stroke='url(#l)' stroke-width=40 stroke-linejoin=round>H</text>
            </svg>
            """,
        ["shadows"] = """
            <div style='position: absolute; left: 30px; top: 30px; width: 80px; height: 50px; background: white; box-shadow: 4px 4px 8px rgba(0, 0, 0, 0.6)'></div>
            <div style='position: absolute; left: 130px; top: 30px; width: 40px; height: 40px; background: #3366cc; box-shadow: 0 0 0 5px #cc3333'></div>
            """,
        ["clips"] = """
            <div style='position: absolute; left: 20px; top: 20px; width: 80px; height: 80px; border-radius: 40px; overflow: hidden; background: #ddd'>
              <div style='width: 40px; height: 120px; background: #cc3333'></div>
            </div>
            <div style='position: absolute; left: 120px; top: 20px; width: 50px; height: 50px; overflow: hidden'>
              <div style='width: 100px; height: 100px; background: #33aa55'></div>
            </div>
            """,
        ["svg"] = """
            <svg style='position: absolute; left: 10px; top: 10px' width='180' height='130'>
              <circle cx='40' cy='40' r='30' fill='#3366cc' />
              <path d='M100 10 L170 60 L100 110 Z' fill='none' stroke='#cc3333' stroke-width='6' stroke-linejoin='round' />
              <rect x='10' y='90' width='60' height='30' fill='#33aa55' fill-opacity='0.5' />
            </svg>
            """,
        ["filters"] = """
            <div style='position: absolute; left: 30px; top: 30px; width: 60px; height: 60px; background: #3366cc; filter: blur(3px)'></div>
            <div style='position: absolute; left: 120px; top: 30px; width: 60px; height: 60px; background: #cc3333; filter: grayscale(1)'></div>
            """,
        ["3d"] = """
            <div style='position: absolute; left: 50px; top: 30px; width: 100px; height: 80px; background: #3366cc; transform: perspective(200px) rotateY(40deg)'></div>
            """,
        // The instances of a variable font (the bundled Arimo at a weight other than its default) are embedded as static fonts
        ["variable-font"] = """
            <div style='position: absolute; left: 10px; top: 10px; font: bold 24px/1 sans-serif'>Bold text</div>
            <div style='position: absolute; left: 10px; top: 50px; font: 600 18px/1 sans-serif; font-style: italic'>Semi bold</div>
            """,
        ["conic"] = """
            <div style='position: absolute; left: 50px; top: 25px; width: 100px; height: 100px; border-radius: 50%; background: conic-gradient(red, yellow, lime, aqua, blue, magenta, red)'></div>
            """,
    };

    [Fact]
    public void PrintToPdf_Example()
    {
        #region PdfPrintExtensions_PrintToPdf
        // The rendering backend keeps and decodes the images, and rasterizes what PDF cannot draw
        using var context = new BrowsingContext(new BrowsingContextOptions { RenderingBackend = new ImagingRenderingBackend() });
        context.Navigate("https://example.com/", _ => """
            <!DOCTYPE html>
            <html lang="en">
            <title>Monthly report</title>
            <style>@page { size: A4; margin: 2cm }</style>
            <h1>Monthly report</h1>
            <p>See the <a href="https://example.com/details">details</a>.</p>
            """);
        context.EventLoop.RunUntilIdle();

        // A tagged PDF document (PDF/UA-1): text, links, bookmarks and the structure of the document
        var pdf = context.PrintToPdf(options: new PdfPrintOptions { PdfUAConformance = PdfUAConformance.PdfUA1 });
        var bytes = pdf.ToByteArray();
        #endregion

        var reopened = PdfDocument.Open(bytes);
        Assert.Single(reopened.Pages);
        Assert.Equal("Monthly report", reopened.Information.Title);
        Assert.Equal("Monthly report", Assert.Single(reopened.Outlines).Title);
    }

    [Fact]
    public void PrintToPdf_OnePagePerPrintedPage()
    {
        var context = _pages.Load("""
            <style>
              @page { size: 100px 80px; margin: 10px; background: yellow }
              @page :left { margin: 20px }
              #a { height: 60px; background: lime }
            </style>
            <div id=a></div>
            <div style='height: 10px; background: blue'></div>
            """);

        var pdf = Reopen(context.PrintToPdf());

        Assert.Equal(2, pdf.Pages.Count);
        Assert.Equal(75, pdf.Pages[0].MediaBox.Width, 6);
        Assert.Equal(60, pdf.Pages[0].MediaBox.Height, 6);
        AssertRendersAsTheRasterizer(context, pdf);
    }

    [Fact]
    public void PrintToPdf_IsTraced()
    {
        // Only the activities of this test: the ones of the trace of its parent activity
        using var parent = new System.Diagnostics.Activity("test");
        parent.Start();
        var activities = new System.Collections.Concurrent.ConcurrentQueue<System.Diagnostics.Activity>();
        using var listener = new System.Diagnostics.ActivityListener
        {
            ShouldListenTo = source => source.Name == "Meziantou.Framework.WebPlatform",
            Sample = (ref System.Diagnostics.ActivityCreationOptions<System.Diagnostics.ActivityContext> options) => options.TraceId == parent.TraceId ? System.Diagnostics.ActivitySamplingResult.AllDataAndRecorded : System.Diagnostics.ActivitySamplingResult.None,
            ActivityStopped = activities.Enqueue,
        };
        System.Diagnostics.ActivitySource.AddActivityListener(listener);

        var context = _pages.Load("<style>@page { size: 100px 80px; margin: 0 }</style><div style='height: 120px'></div>");
        var pdf = context.PrintToPdf();

        var print = Assert.Single(activities, activity => activity.OperationName == "webplatform.print");
        Assert.Equal(pdf.Pages.Count, print.GetTagItem("webplatform.print.pages"));
        Assert.Equal(2, pdf.Pages.Count);
        Assert.Equal(System.Diagnostics.ActivityStatusCode.Unset, print.Status);

        // The layout of the paged media is part of the printing
        Assert.Contains(activities, activity => activity.OperationName == "webplatform.layout" && activity.ParentSpanId == print.SpanId);
    }

    [Theory]
    [MemberData(nameof(RenderingCases))]
    public void PrintToPdf_RendersAsTheRasterizer(string name)
    {
        var context = _pages.Load(PageStyle + $"<meta data-case='{name}'>" + RenderingDocuments[name]);

        var pdf = Reopen(context.PrintToPdf());

        AssertRendersAsTheRasterizer(context, pdf);
    }

    [Fact]
    public void PrintToPdf_SvgGlyphsAreRasterized()
    {
        // The glyphs of the font of the tests of Imaging are SVG documents: the fonts of PDF do not draw them, so they are
        // images of the page
        _pages.Resources["/svg.ttf"] = (Meziantou.Framework.Imaging.CorpusGenerator.Common.FontSamples.SvgBoxes().Build(), "font/ttf");
        var context = _pages.Load(PageStyle + """
            <style>
              @font-face { font-family: Svg; src: url(/svg.ttf) }
              p { margin: 10px; color: blue }
            </style>
            <p style='font: 32px/1 Svg'>ABE</p>
            """);

        var pdf = Reopen(context.PrintToPdf());

        var xobjects = pdf.Pages[0].Resources!.Get<PdfDictionary>(PdfName.Create("XObject"));
        Assert.NotNull(xobjects);
        Assert.NotEmpty(xobjects.Keys);
        Assert.Equal("ABE", pdf.Pages[0].ExtractText());
        AssertRendersAsTheRasterizer(context, pdf);
    }

    [Fact]
    public void PrintToPdf_ColorGlyphsThatOverhangAreNotClipped()
    {
        // The SVG document of A draws a red rectangle of half an em left of the origin of the glyph, and from the baseline to
        // half an em below it: outside of the advance and of the descent of the font
        var builder = Meziantou.Framework.Imaging.CorpusGenerator.Common.FontSamples.SvgBoxes();
        builder.RawTables["SVG "] = Meziantou.Framework.Imaging.CorpusGenerator.Common.FontSamples.WriteSvgTable([(
            Meziantou.Framework.Imaging.CorpusGenerator.Common.FontSamples.SvgA,
            Meziantou.Framework.Imaging.CorpusGenerator.Common.FontSamples.SvgA,
            System.Text.Encoding.UTF8.GetBytes("<svg xmlns='http://www.w3.org/2000/svg'><rect id='glyph2' x='-512' y='-256' width='512' height='768' fill='red'/></svg>"))]);
        _pages.Resources["/svg.ttf"] = (builder.Build(), "font/ttf");
        var context = _pages.Load(PageStyle + """
            <style>@font-face { font-family: Svg; src: url(/svg.ttf) }</style>
            <p style='position: absolute; left: 60px; top: 20px; margin: 0; font: 64px/1 Svg'>A</p>
            """);

        var pdf = Reopen(context.PrintToPdf());

        // At 64px, the rectangle is 32px wide from x = 28, and 48px high from 16px above the baseline
        using var page = PdfRenderer.RenderPage(pdf.Pages[0], new PdfRenderOptions { Dpi = 96, UseSystemFonts = false });
        Assert.Equal(new Rgba32(255, 0, 0, 255), page.Frames[0][40, 85]);
        AssertRendersAsTheRasterizer(context, pdf);
    }

    [Fact]
    public void PrintToPdf_TextIsEmbeddedAndExtractable()
    {
        var context = _pages.Load(PageStyle + LoadFont() + "<style>p { font: 14px Noto; margin: 0 }</style><p>office hours</p><p>Café — 1€</p>");

        var pdf = Reopen(context.PrintToPdf());
        var page = pdf.Pages[0];
        var fonts = page.Resources!.Get<PdfDictionary>(PdfName.Create("Font"))!;
        var type0 = Assert.IsType<PdfDictionary>(fonts.GetResolved(Assert.Single(fonts.Keys)));

        Assert.Equal("office hours\nCafé — 1€", page.ExtractText());
        Assert.Equal("Type0", type0.GetName(PdfName.Create("Subtype"))!.Value);
        Assert.Matches("^[A-Z]{6}\\+", type0.GetName(PdfName.Create("BaseFont"))!.Value);
    }

    [Fact]
    public void PrintToPdf_VariableFontsAreEmbedded()
    {
        var context = _pages.Load(PageStyle + """
            <style>p { font: 14px sans-serif; margin: 0 }</style>
            <p>Invoice 42</p><p>Other words</p>
            <p style='font-weight: bold'>Bold one</p><p style='font-weight: bold'>Bold two</p>
            <p style='font-weight: 600'>Semi bold</p>
            <p style='font-style: italic'>Italic</p>
            """);

        var pdf = Reopen(context.PrintToPdf());
        var page = pdf.Pages[0];

        // One font for each instance, not for each run
        var fonts = page.Resources!.Get<PdfDictionary>(PdfName.Create("Font"))!;
        Assert.Equal(4, fonts.Keys.Count());
        foreach (var key in fonts.Keys)
        {
            var type0 = Assert.IsType<PdfDictionary>(fonts.GetResolved(key));
            var cidFont = Assert.IsType<PdfDictionary>(type0.Get<PdfArray>(PdfName.Create("DescendantFonts"))!.GetResolved(0));
            Assert.Equal("CIDFontType2", cidFont.GetName(PdfName.Create("Subtype"))!.Value);
            Assert.NotNull(cidFont.Get<PdfDictionary>(PdfName.Create("FontDescriptor"))!.GetResolved(PdfName.Create("FontFile2")));
        }

        Assert.Equal("Invoice 42\nOther words\nBold one\nBold two\nSemi bold\nItalic", page.ExtractText());
        AssertRendersAsTheRasterizer(context, pdf);
    }

    [Fact]
    public void PrintToPdf_CffTwoFontsAreEmbedded()
    {
        _pages.Resources["/cjk.otf"] = (File.ReadAllBytes(RepositoryPaths.Fonts / "noto-sans-cjk-variable/NotoSansCJKjp-Variable.subset.otf"), "font/otf");
        var text = GetText(RepositoryPaths.Fonts / "noto-sans-cjk-variable/NotoSansCJKjp-Variable.subset.otf", 5);
        var context = _pages.Load(PageStyle + $$"""
            <style>@font-face { font-family: Cjk; src: url(/cjk.otf); font-weight: 100 900 } p { font: 20px/1.5 Cjk; margin: 0 }</style>
            <p>{{text}}</p><p style='font-weight: 900'>{{text}}</p>
            """);

        var pdf = Reopen(context.PrintToPdf());
        var page = pdf.Pages[0];

        Assert.Equal(2, page.Resources!.Get<PdfDictionary>(PdfName.Create("Font"))!.Keys.Count());
        Assert.DoesNotContain("BLANKA", GetFontNames(page), StringComparison.Ordinal);
        Assert.Equal(text + "\n" + text, page.ExtractText());
        AssertRendersAsTheRasterizer(context, pdf);
    }

    [Theory]
    [InlineData(0x0002)]
    [InlineData(0x0200)]
    public void PrintToPdf_RestrictedFonts(int fsType)
    {
        var font = File.ReadAllBytes(RepositoryPaths.Fonts / "noto-sans/NotoSans-Regular.subset.ttf");
        SetEmbeddingPermissions(font, fsType);
        _pages.Resources["/restricted.ttf"] = (font, "font/ttf");
        var context = _pages.Load(PageStyle + "<style>@font-face { font-family: Restricted; src: url(/restricted.ttf) } p { font: 14px Restricted; margin: 0 }</style><p>office hours</p>");

        var pdf = Reopen(context.PrintToPdf());
        Assert.Equal("BLANKA+Invisible", GetFontNames(pdf.Pages[0]));
        Assert.Equal("office hours", pdf.Pages[0].ExtractText());
        AssertRendersAsTheRasterizer(context, pdf);

        var embedded = Reopen(context.PrintToPdf(options: new PdfPrintOptions { IgnoreFontEmbeddingRestrictions = true }));
        Assert.DoesNotContain("BLANKA", GetFontNames(embedded.Pages[0]), StringComparison.Ordinal);
        Assert.Equal("office hours", embedded.Pages[0].ExtractText());
    }

    [Fact]
    public void PrintToPdf_LayeredColorGlyphsHaveTheirTextOnce()
    {
        // A and B are made of layers (COLR version 0), C has no color
        _pages.Resources["/colr.ttf"] = (Meziantou.Framework.Imaging.CorpusGenerator.Common.FontSamples.ColorBoxes().Build(), "font/ttf");
        var context = _pages.Load(PageStyle + "<style>@font-face { font-family: Colr; src: url(/colr.ttf) } p { font: 32px/1 Colr; margin: 10px }</style><p>ABC</p>");

        var pdf = Reopen(context.PrintToPdf(options: new PdfPrintOptions { IgnoreFontEmbeddingRestrictions = true }));

        Assert.Equal("BLANKA+Invisible", GetFontNames(pdf.Pages[0]));
        Assert.Equal("ABC", pdf.Pages[0].ExtractText());
        AssertRendersAsTheRasterizer(context, pdf);
    }

    [Theory]
    [MemberData(nameof(EmojiFonts))]
    public void PrintToPdf_EmojiAreExtractable(string name)
    {
        var path = EmojiFontPath(name);
        _pages.Resources["/emoji.ttf"] = (File.ReadAllBytes(path), "font/ttf");
        var text = GetText(path, 2);
        var context = _pages.Load(PageStyle + $"<style>@font-face {{ font-family: ColorEmoji; src: url(/emoji.ttf) }} p {{ font: 32px/1 ColorEmoji; margin: 10px }}</style><p>{text}</p>");

        var pdf = Reopen(context.PrintToPdf());

        Assert.Equal(text, pdf.Pages[0].ExtractText());
        Assert.Contains("Type3", GetFontSubtypes(pdf.Pages[0]));
        Assert.Null(pdf.Pages[0].Resources!.Get<PdfDictionary>(PdfName.Create("XObject")));
        AssertHasColors(pdf);
        AssertRendersAsTheRasterizer(context, pdf);
    }

    [Theory]
    [InlineData("bold and italic", "<p style='font-weight: bold; font-style: italic'>{0}</p>")]
    [InlineData("rotated", "<p style='transform: rotate(20deg); width: 100px'>{0}</p>")]
    [InlineData("opacity", "<p style='opacity: 0.4'>{0}</p>")]
    [InlineData("letter spacing", "<p style='letter-spacing: 7px'>{0}</p>")]
    public void PrintToPdf_EmojiWithAStyleAreShownWithAFont(string name, string html)
    {
        foreach (var font in EmojiFonts.Select(row => row.Data))
        {
            var path = EmojiFontPath(font);
            _pages.Resources["/emoji.ttf"] = (File.ReadAllBytes(path), "font/ttf");
            var text = GetText(path, 2);
            var context = _pages.Load(PageStyle + $"<meta data-case='{name}-{font}'><style>@font-face {{ font-family: ColorEmoji; src: url(/emoji.ttf) }} p {{ font: 32px/1 ColorEmoji; margin: 20px }}</style>" + html.Replace("{0}", text, StringComparison.Ordinal));

            var pdf = Reopen(context.PrintToPdf());

            // (a space is read between the glyphs that are far from each other)
            Assert.Equal(text, pdf.Pages[0].ExtractText().Replace(" ", "", StringComparison.Ordinal));
            Assert.DoesNotContain("/Subtype /Image", GetImages(pdf), StringComparison.Ordinal);
            AssertHasColors(pdf);
            AssertRendersAsTheRasterizer(context, pdf);
        }
    }

    [Fact]
    public void PrintToPdf_RepeatedEmojiAreWrittenOnce()
    {
        _pages.Resources["/emoji.ttf"] = (File.ReadAllBytes(EmojiFontPath("cbdt")), "font/ttf");
        const string Style = "<style>@font-face { font-family: ColorEmoji; src: url(/emoji.ttf) } p { font: 16px/1 ColorEmoji; margin: 4px }</style>";
        var once = _pages.Load(PageStyle + Style + "<p>😀</p>").PrintToPdf().ToByteArray();
        var repeated = _pages.Load(PageStyle + Style + string.Concat(Enumerable.Range(0, 20).Select(i => $"<p style='font-size: {10 + i}px'>😀</p>")), height: 800).PrintToPdf().ToByteArray();

        // An image has the size of the emoji it draws, so each one would be another image of a few kilobytes
        Assert.InRange(repeated.Length - once.Length, 0, 20 * 500);
    }

    [Theory]
    [InlineData("shadow", "<p style='text-shadow: 3px 3px red'>\U0001F308</p>", "\U0001F308")]
    [InlineData("translucent", "<p style='color: rgb(0 0 0 / 0.5)'>\U0001F308</p>", "\U0001F308")]
    [InlineData("two texts", "<p>\u2764</p><p>\u2764\uFE0F</p>", "\u2764\n\u2764\uFE0F")]
    public void PrintToPdf_EmojiAFontCannotShowAreRasterized(string name, string html, string expected)
    {
        _pages.Resources["/emoji.ttf"] = (File.ReadAllBytes(RepositoryPaths.Fonts / "noto-color-emoji/Noto-COLRv1.subset.ttf"), "font/ttf");
        var context = _pages.Load(PageStyle + $"<meta data-case='{name}'><style>@font-face {{ font-family: ColorEmoji; src: url(/emoji.ttf) }} p {{ font: 32px/1 ColorEmoji; margin: 10px }}</style>" + html);

        var pdf = Reopen(context.PrintToPdf());

        Assert.Equal(expected, pdf.Pages[0].ExtractText());
        Assert.Contains("/Subtype /Image", GetImages(pdf), StringComparison.Ordinal);
        AssertHasColors(pdf);
        AssertRendersAsTheRasterizer(context, pdf);
    }

    [Theory]
    [InlineData(0xF0B00, true)] // A linear gradient that has the color of the text
    [InlineData(0xF0B06, false)] // The color of the text
    [InlineData(0xF0B07, true)] // The color of the text, with an opacity
    [InlineData(0xF0500, false)] // A linear gradient that pads
    [InlineData(0xF0100, true)] // A linear gradient that repeats
    public void PrintToPdf_TheColorGlyphsThatPdfApproximatesAreRasterized(int character, bool isRasterized)
    {
        _pages.Resources["/tests.ttf"] = (File.ReadAllBytes(RepositoryPaths.Fonts / "color-fonts/test_glyphs-glyf_colr_1.ttf"), "font/ttf");
        var context = _pages.Load(PageStyle + $"<meta data-case='{character:X}'><style>@font-face {{ font-family: Tests; src: url(/tests.ttf) }} p {{ font: 32px/1 Tests; margin: 10px; color: rgb(0, 80, 160) }}</style><p>{char.ConvertFromUtf32(character)}</p>");

        var pdf = Reopen(context.PrintToPdf());

        Assert.Equal(char.ConvertFromUtf32(character), pdf.Pages[0].ExtractText());
        Assert.Equal(isRasterized, GetImages(pdf).Contains("/Subtype /Image", StringComparison.Ordinal));
        AssertRendersAsTheRasterizer(context, pdf);
    }

    [Fact]
    public void PrintToPdf_EmojiOfAFontThatCannotBeEmbeddedAreRasterized()
    {
        var font = File.ReadAllBytes(EmojiFontPath("colr1"));
        SetEmbeddingPermissions(font, 0x0002);
        _pages.Resources["/emoji.ttf"] = (font, "font/ttf");
        var text = GetText(EmojiFontPath("colr1"), 2);
        var context = _pages.Load(PageStyle + $"<style>@font-face {{ font-family: ColorEmoji; src: url(/emoji.ttf) }} p {{ font: 32px/1 ColorEmoji; margin: 10px }}</style><p>{text}</p>");

        var restricted = Reopen(context.PrintToPdf());
        var ignored = Reopen(context.PrintToPdf(options: new PdfPrintOptions { IgnoreFontEmbeddingRestrictions = true }));

        Assert.Equal(text, restricted.Pages[0].ExtractText());
        Assert.Contains("/Subtype /Image", GetImages(restricted), StringComparison.Ordinal);
        Assert.Contains("Type3", GetFontSubtypes(ignored.Pages[0]));
        AssertRendersAsTheRasterizer(context, restricted);
    }

    [Fact]
    public void PrintToPdf_OpaqueEmojiConformToPdfA1()
    {
        // PDF/A-1 has no transparency: the image of an emoji has a soft mask, its Type 3 glyph has none
        _pages.Resources["/emoji.ttf"] = (File.ReadAllBytes(EmojiFontPath("colr1")), "font/ttf");
        var text = GetText(EmojiFontPath("colr1"), 1);
        var context = _pages.Load(PageStyle + $"<style>@font-face {{ font-family: ColorEmoji; src: url(/emoji.ttf) }}</style><p style='font: 32px/1 ColorEmoji'>{text}</p>");

        var pdf = Reopen(context.PrintToPdf(options: new PdfPrintOptions { PdfAConformance = PdfAConformance.PdfA1B }));

        Assert.Equal(text, pdf.Pages[0].ExtractText());
    }

    /// <summary>Asserts that the first page is not in shades of gray: the emoji are drawn, not another glyph or nothing.</summary>
    private static void AssertHasColors(PdfDocument pdf)
    {
        using var page = PdfRenderer.RenderPage(pdf.Pages[0], new PdfRenderOptions { Dpi = 96, UseSystemFonts = false });
        var frame = page.Frames[0];
        var count = 0;
        for (var y = 0; y < page.Height; y++)
        {
            for (var x = 0; x < page.Width; x++)
            {
                var pixel = frame[x, y];
                if (Math.Max(pixel.R, Math.Max(pixel.G, pixel.B)) - Math.Min(pixel.R, Math.Min(pixel.G, pixel.B)) > 48)
                {
                    count++;
                }
            }
        }

        Assert.True(count > 100, $"The page has {count} colored pixels");
    }

    private static string[] GetFontSubtypes(PdfPage page)
    {
        var fonts = page.Resources!.Get<PdfDictionary>(PdfName.Create("Font"))!;
        return [.. fonts.Keys.Select(key => ((PdfDictionary)fonts.GetResolved(key)!).GetName(PdfName.Create("Subtype"))!.Value).Order(StringComparer.Ordinal)];
    }

    /// <summary>Gets the images drawn by the content of the first page, which are not those of the Type 3 glyphs.</summary>
    private static string GetImages(PdfDocument pdf)
    {
        var result = new System.Text.StringBuilder();
        Append(pdf.Pages[0].Resources);
        return result.ToString();

        void Append(PdfDictionary? resources)
        {
            if (resources?.Get<PdfDictionary>(PdfName.Create("XObject")) is not { } xobjects)
                return;

            foreach (var dictionary in xobjects.Keys.Select(key => xobjects.Get<PdfStream>(key)!.Dictionary))
            {
                result.Append("/Subtype /").Append(dictionary.GetName(PdfName.Create("Subtype"))!.Value).Append(' ');
                Append(dictionary.Get<PdfDictionary>(PdfName.Create("Resources")));
            }
        }
    }

    public static TheoryData<string> EmojiFonts => ["cbdt", "sbix", "colr1"];

    private static string EmojiFontPath(string name) => name switch
    {
        "cbdt" => RepositoryPaths.Root / "tests" / "Meziantou.Framework.WebPlatform.Imaging.Tests" / "TestData" / "NotoColorEmoji-subset.ttf",
        "sbix" => RepositoryPaths.Fonts / "color-fonts/twemoji_smiley-sbix.ttf",
        _ => RepositoryPaths.Fonts / "color-fonts/twemoji_smiley-glyf_colr_1.ttf",
    };

    /// <summary>Gets a text of the first visible characters a font has.</summary>
    internal static string GetText(string path, int count)
    {
        var environment = new Meziantou.Framework.Fonts.PooledFontEnvironment(Meziantou.Framework.Fonts.FontResourceLimits.Default, 64L * 1024 * 1024);
        var face = Meziantou.Framework.Fonts.FontLoader.Load(File.ReadAllBytes(path), environment)[0];
        var characters = Enumerable.Range(0x100, 0x1FFFF)
            .Where(c => c is < 0xD800 or > 0xFFFF && face.MapCodePoint(c) != 0 && System.Text.Rune.GetUnicodeCategory(new System.Text.Rune(c)) is System.Globalization.UnicodeCategory.OtherLetter or System.Globalization.UnicodeCategory.OtherSymbol)
            .Take(count);
        var text = string.Concat(characters.Select(char.ConvertFromUtf32));
        Assert.NotEmpty(text);
        return text;
    }

    private static string GetFontNames(PdfPage page)
    {
        var fonts = page.Resources!.Get<PdfDictionary>(PdfName.Create("Font"))!;
        return string.Join(' ', fonts.Keys.Select(key => ((PdfDictionary)fonts.GetResolved(key)!).GetName(PdfName.Create("BaseFont"))!.Value));
    }

    private static void SetEmbeddingPermissions(byte[] font, int fsType)
    {
        for (var record = 12; ; record += 16)
        {
            if (font.AsSpan(record, 4).SequenceEqual("OS/2"u8))
            {
                var offset = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(font.AsSpan(record + 8));
                System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(font.AsSpan(offset + 8), (ushort)fsType);
                return;
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PrintToPdf_TheDataOfAPngImageIsStoredWhenItHasTheColorsOfThePage(bool hasColorProfile)
    {
        // A texture in a PNG file compressed with care: its data is stored as it is, unless its colors are converted to sRGB
        var pixels = new Meziantou.Framework.Imaging.Rgb24[300 * 200];
        for (var i = 0; i < pixels.Length; i++)
        {
            var (x, y) = (i % 300, i / 300);
            var texture = ((x % 37 * 31) ^ (y % 11 * 17)) % 13;
            pixels[i] = new((byte)(((x + y) / 7) + texture), (byte)(((x + y) / 7) + (texture * 2)), (byte)(100 + texture));
        }

        using var image = Meziantou.Framework.Imaging.Image.ImportPixelData<Meziantou.Framework.Imaging.Rgb24>(pixels, 300, 200);
        if (hasColorProfile)
        {
            image.Metadata.IccProfile = Meziantou.Framework.Imaging.Metadata.IccProfile.DisplayP3;
        }

        using var png = new MemoryStream();
        image.Save(png, new Meziantou.Framework.Imaging.Formats.PngEncoder { Effort = 8 });
        _pages.Resources["/a.png"] = (png.ToArray(), "image/png");
        var context = _pages.Load(PageStyle + "<img src='/a.png' width=90 height=60>");

        var pdf = Reopen(context.PrintToPdf());
        var stream = Assert.IsType<PdfStream>(Assert.Single(GetXObjects(pdf.Pages[0])));

        Assert.Equal(!hasColorProfile, png.ToArray().AsSpan().IndexOf(stream.EncodedData.Span) > 0);
        var decoded = new byte[300 * 200 * 3];
        image.Frames[0].CopyPixelBytesTo(decoded);
        Assert.Equal(!hasColorProfile, decoded.AsSpan().SequenceEqual(stream.GetDecodedData()));
    }

    [Fact]
    public void PrintToPdf_ImagesAreEmbedded()
    {
        // A PNG image with transparent pixels (an image and its soft mask), and a JPEG image (embedded as it is)
        var colors = new Rgba32[20 * 20];
        for (var i = 0; i < colors.Length; i++)
        {
            colors[i] = i % 20 < 10 ? new Rgba32(255, 0, 0, 255) : new Rgba32(0, 128, 0, 128);
        }

        using var jpeg = new Image<Rgba32>(20, 20, new Rgba32(0, 160, 220, 255));
        using var jpegData = new MemoryStream();
        jpeg.Save(jpegData, new Meziantou.Framework.Imaging.Formats.JpegEncoder { Quality = 95 });
        _pages.Resources["/a.png"] = (TestPages.CreatePng(20, 20, colors), "image/png");
        _pages.Resources["/b.jpg"] = (jpegData.ToArray(), "image/jpeg");
        var context = _pages.Load(PageStyle + "<img src='/a.png'><img src='/b.jpg'><img src='/b.jpg' width=60 height=30>");

        var pdf = Reopen(context.PrintToPdf());
        var xobjects = pdf.Pages[0].Resources!.Get<PdfDictionary>(PdfName.Create("XObject"))!;
        var images = xobjects.Keys.Select(key => Assert.IsType<PdfStream>(xobjects.GetResolved(key))).ToList();

        // The JPEG image drawn twice is embedded once
        Assert.Equal(2, images.Count);
        Assert.Contains(images, image => image.Dictionary.ContainsKey(PdfName.Create("SMask")));
        Assert.Contains(images, image => image.Dictionary.GetName(PdfName.Create("Filter"))?.Value == "DCTDecode");
        AssertRendersAsTheRasterizer(context, pdf);
    }

    [Fact]
    public void PrintToPdf_ImageLargerThanTheDefaultLimitsOfImaging()
    {
        // The default limit of Meziantou.Framework.Imaging is 32,768 pixels per side, the one of the rendering backend 268,435,456 pixels
        const int Width = 40_000;
        _pages.Resources["/a.png"] = (TestPages.CreatePng(Width, 1, [.. Enumerable.Repeat(new Rgba32(0, 128, 0, 255), Width)]), "image/png");
        var context = _pages.Load(PageStyle + "<img src='/a.png' style='display: block; width: 100px; height: 50px'><p>After</p>");

        var pdf = Reopen(context.PrintToPdf());
        var image = Assert.IsType<PdfStream>(Assert.Single(GetXObjects(pdf.Pages[0])));
        Assert.Equal(Width, image.Dictionary.GetInteger(PdfName.Create("Width")));
        Assert.Contains("After", pdf.Pages[0].ExtractText(), StringComparison.Ordinal);
        AssertRendersAsTheRasterizer(context, pdf);
    }

    [Fact]
    public void PrintToPdf_RasterizedContentLargerThanTheDefaultLimitsOfImaging()
    {
        var context = _pages.Load("<style>@page { size: 18000px 100px; margin: 0 }</style><div style='width: 17000px; height: 10px; background: linear-gradient(green, red); filter: blur(1px)'></div><p>After</p>");
        var pdf = Reopen(context.PrintToPdf());
        var image = Assert.IsType<PdfStream>(Assert.Single(GetXObjects(pdf.Pages[0])));
        Assert.InRange(image.Dictionary.GetInteger(PdfName.Create("Width")), 33_000, 35_000);
        Assert.Contains("After", pdf.Pages[0].ExtractText(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(399, 0)]
    [InlineData(400, 1)]
    [InlineData(1200, 3)]
    public void PrintToPdf_MaxImageBytesPerPage(long maxBytes, int expectedCount)
    {
        // Each image uses 400 bytes, and is on its own page: the limit applies to the whole document. The JPEG image is not decoded
        for (var i = 0; i < 3; i++)
        {
            _pages.Resources[$"/{i}.png"] = (TestPages.CreatePng(10, 10, [.. Enumerable.Repeat(new Rgba32(0, (byte)(128 + i), 0, 255), 100)]), "image/png");
        }

        using var jpeg = new Image<Rgba32>(20, 20, new Rgba32(0, 160, 220, 255));
        using var jpegData = new MemoryStream();
        jpeg.Save(jpegData, new Meziantou.Framework.Imaging.Formats.JpegEncoder());
        _pages.Resources["/a.jpg"] = (jpegData.ToArray(), "image/jpeg");
        var context = _pages.Load(PageStyle + "<style>img { display: block; break-after: page }</style><img src='/0.png'><img src='/1.png'><img src='/0.png'><img src='/2.png'><img src='/a.jpg'><p>After</p>", backendOptions: new ImagingRenderingBackendOptions { MaxImageBytesPerPage = maxBytes });
        for (var i = 0; i < 2; i++)
        {
            var pdf = Reopen(context.PrintToPdf());
            Assert.Equal(6, pdf.Pages.Count);
            Assert.Equal(expectedCount + 1, pdf.Pages.SelectMany(GetXObjects).Distinct(ReferenceEqualityComparer.Instance).Count());
            Assert.Contains("After", pdf.Pages[5].ExtractText(), StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("box-shadow: 0 0 8px 4px red", "", 1)]
    [InlineData("box-shadow: inset 0 0 8px 4px red", "", 1)]
    [InlineData("filter: blur(3px)", "", 1)]

    // The appearance or the place of the box changes
    [InlineData("box-shadow: 0 0 8px 4px red", "<div style='position: absolute; left: 100px; top: 20px; width: 40px; height: 40px; box-shadow: 0 0 8px 4px red'></div>", 2)]
    [InlineData("box-shadow: 0 0 8px 4px red", "<div style='position: absolute; left: 20px; top: 20px; width: 40px; height: 40px; box-shadow: 0 0 8px 4px blue'></div>", 2)]
    public void PrintToPdf_ContentRasterizedOnEachPage_IsOneImage(string style, string otherHtml, int expectedCount)
    {
        var context = _pages.Load(PageStyle + $"<div style='position: fixed; left: 20px; top: 20px; width: 40px; height: 40px; background: #ccc; {style}'></div>" + otherHtml + string.Concat(Enumerable.Repeat("<div style='height: 150px'></div>", 5)));
        var pdf = Reopen(context.PrintToPdf());
        Assert.Equal(5, pdf.Pages.Count);
        Assert.All(pdf.Pages, page => Assert.NotEmpty(GetXObjects(page)));
        Assert.Equal(expectedCount, pdf.Pages.SelectMany(GetXObjects).Distinct(ReferenceEqualityComparer.Instance).Count());
        AssertRendersAsTheRasterizer(context, pdf);
    }

    /// <summary>Returns the images and the forms of the resources of a page.</summary>
    private static List<PdfObject> GetXObjects(PdfPage page)
    {
        var xobjects = page.Resources?.Get<PdfDictionary>(PdfName.Create("XObject"));
        return xobjects is null ? [] : [.. xobjects.Keys.Select(key => xobjects.GetResolved(key)!)];
    }

    [Theory]
    [InlineData("box-shadow: 0 4px 12px black", true)]
    [InlineData("box-shadow: 0 0 1px black", true)]
    [InlineData("box-shadow: 3px 3px 9px rgba(200, 30, 90, 0.4); border-radius: 12px", true)]
    [InlineData("box-shadow: inset 2px 2px 10px 3px blue", true)]
    [InlineData("box-shadow: inset 0 0 6px green; border-radius: 50%", true)]
    [InlineData("box-shadow: 0 0 20px 4px teal; transform: scale(-1.5, 0.7)", true)]
    [InlineData("box-shadow: 0 0 8px black; transform: rotate(20deg)", false)]
    [InlineData("filter: drop-shadow(0 0 4px black)", false)]
    public void PrintToPdf_ShadowOfASingleColor_IsAnAlphaMask(string style, bool isMask)
    {
        var context = _pages.Load(PageStyle + $"<div style='position: absolute; left: 60px; top: 40px; width: 70px; height: 50px; background: #eee; {style}'></div>");
        var pdf = Reopen(context.PrintToPdf());
        var xobjects = pdf.Pages[0].Resources!.Get<PdfDictionary>(PdfName.Create("XObject"))!;
        var image = Assert.IsType<PdfStream>(xobjects.GetResolved(Assert.Single(xobjects.Keys)));
        var mask = image.Dictionary.Get<PdfStream>(PdfName.Create("SMask"))!;

        // The color of the shadow is stored once, in the palette of the image
        Assert.Equal(isMask, image.Dictionary.GetResolved(PdfName.Create("ColorSpace")) is PdfArray);
        Assert.True(mask.Dictionary.GetInteger(PdfName.Create("Width")) > 40);
        AssertRendersAsTheRasterizer(context, pdf);

        // The same document gives the same bytes
        Assert.Equal(context.PrintToPdf().ToByteArray(), context.PrintToPdf().ToByteArray());
    }

    public static TheoryData<int, double, double, double> BlurredShapes
    {
        get
        {
            var data = new TheoryData<int, double, double, double>();
            foreach (var kind in (int[])[0, 1, 2, 3])
            {
                // Below and above the deviation of 2 pixels from which the blur is three box blurs, odd and even boxes
                foreach (var sigma in (double[])[0.1, 0.8, 1.9, 2.1, 3, 6.5, 40])
                {
                    data.Add(kind, sigma, 1, 1);
                }

                data.Add(kind, 3, -1.5, 0.75);
                data.Add(kind, 1.5, 0.5, -2);
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(BlurredShapes))]
    public void BlurredShapeMask_HasTheAlphaOfTheRenderingBackend(int kind, double sigma, double scaleX, double scaleY)
    {
        const int Width = 90;
        const int Height = 70;
        var backend = new ImagingRenderingBackend();
        var paint = new DisplayPaint(new DisplayColor(0, 0, 0, 0.8f)) { BlurSigma = sigma };

        // In the area, then partly and entirely outside it
        foreach (var (x, y) in ((double, double)[])[(20.25, 15.5), (-12, 40.75), (400, 0)])
        {
            var transform = DisplayMatrix.Translation(scaleX < 0 ? Width : 0, scaleY < 0 ? Height : 0).PreConcat(DisplayMatrix.Scale(scaleX, scaleY));
            var item = CreateItem(new PhysicalRect(x, y, 40, 30));
            var mask = new byte[Width * Height];
            mask.AsSpan().Fill(42);
            Assert.True(BlurredShapeMask.TryRasterize(item, transform, Width, Height, backend, mask));

            using var surface = backend.CreateSurface(Width, Height, RenderingSurfaceOptions.Default)!;
            surface.Draw(new DisplayList([SaveItem.Instance, new TransformItem(transform), item, RestoreItem.Instance], new PhysicalSize(Width, Height)));
            var pixels = new byte[Width * Height * 4];
            surface.ReadPixels(0, 0, Width, Height, pixels);
            for (var i = 0; i < mask.Length; i++)
            {
                Assert.InRange(mask[i], pixels[(i * 4) + 3] - 1, pixels[(i * 4) + 3] + 1);
            }
        }

        DisplayItem CreateItem(PhysicalRect rect)
        {
            var rounded = new RoundedRect(rect, new BorderRadii((9, 5), (3, 3), (12, 12), (0, 0)));
            return kind switch
            {
                0 => new DrawRectItem(rect, paint),
                1 => new DrawRoundedRectItem(rounded, paint),
                2 => new DrawPathItem(DisplayPath.FromRoundedRect(rounded), paint),
                _ => new DrawRingItem(new RoundedRect(new PhysicalRect(rect.X - 6, rect.Y - 6, rect.Width + 12, rect.Height + 12), rounded.Radii), rounded, paint),
            };
        }
    }

    [Fact]
    public void BlurredShapeMask_LeavesTheOtherItemsToTheBackend()
    {
        var backend = new ImagingRenderingBackend();
        var paint = new DisplayPaint(new DisplayColor(0, 0, 0, 1)) { BlurSigma = 3 };
        var rect = new PhysicalRect(5, 5, 10, 10);
        var mask = new byte[400];
        Assert.True(TryRasterize(new DrawRectItem(rect, paint), DisplayMatrix.Identity));
        Assert.False(TryRasterize(new DrawRectItem(rect, paint with { BlurSigma = 0 }), DisplayMatrix.Identity));
        Assert.False(TryRasterize(new DrawRectItem(rect, paint with { BlurSigma = double.NaN }), DisplayMatrix.Identity));
        Assert.False(TryRasterize(new DrawRectItem(rect, paint with { BlendMode = BlendMode.Multiply }), DisplayMatrix.Identity));
        Assert.False(TryRasterize(new DrawRectItem(rect, paint), new DisplayMatrix(1, 0.5, 0, 1, 0, 0)));
        Assert.False(TryRasterize(new DrawRectItem(rect, paint), new DisplayMatrix(0, 0, 0, 1, 0, 0)));

        // Nothing is drawn
        Assert.True(TryRasterize(new DrawRectItem(rect, paint with { Color = new DisplayColor(0, 0, 0, 0) }), DisplayMatrix.Identity));
        Assert.All(mask, alpha => Assert.Equal(0, alpha));

        bool TryRasterize(DisplayItem item, DisplayMatrix transform) => BlurredShapeMask.TryRasterize(item, transform, 20, 20, backend, mask);
    }

    [Fact]
    public void PrintToPdf_LayersWithOtherBackdrops_HaveTheirOwnImages()
    {
        // The two pages rasterize the same items at the same place, except the filter of the backdrop of a layer
        var context = _pages.Load(PageStyle + CreatePage("invert(1)", "auto") + CreatePage("invert(0)", "page"));
        var pdf = Reopen(context.PrintToPdf());
        Assert.Equal(2, pdf.Pages.Count);
        AssertRendersAsTheRasterizer(context, pdf);

        static string CreatePage(string backdropFilter, string breakBefore)
            => $"<div style='break-before: {breakBefore}; width: 60px; height: 60px; background: #fc0; filter: brightness(0.9)'><div style='width: 40px; height: 40px; backdrop-filter: {backdropFilter}'></div></div>";
    }

    [Fact]
    public void PrintToPdf_Canceled_Stops()
    {
        var context = _pages.Load(PageStyle + "<p>a</p>");
        using var source = new CancellationTokenSource();
        var afterPrintCount = 0;
        var window = context.Document!.DefaultView!;
        window.AddEventListener("beforeprint", _ => source.Cancel());
        window.AddEventListener("afterprint", _ => afterPrintCount++);

        // The token is canceled when the printing has started
        Assert.Throws<OperationCanceledException>(() => context.PrintToPdf(printOptions: null, options: null, source.Token));
        Assert.Equal(1, afterPrintCount);

        // ...and before it starts
        using var stream = new MemoryStream();
        Assert.Throws<OperationCanceledException>(() => context.PrintToPdf(stream, printOptions: null, options: null, source.Token));
        Assert.Equal(1, afterPrintCount);
        Assert.Equal(0, stream.Length);

        // The document can be printed again
        Assert.Single(context.PrintToPdf(printOptions: null, options: null, CancellationToken.None).Pages);
    }

    [Fact]
    public void PrintToPdf_CanvasesHaveTheirOwnImages()
    {
        _pages.Resources["/a.png"] = (TestPages.CreatePng(2, 1, new Rgba32(255, 255, 0, 255), new Rgba32(0, 128, 0, 255)), "image/png");
        var context = _pages.Load(PageStyle + "<canvas id=a width=60 height=40></canvas><canvas id=b width=60 height=40></canvas><img src='/a.png' width=20 height=20><img src='/a.png' width=40 height=20>", scriptingEnabled: true);
        Fill("a", "red");
        Fill("b", "blue");

        var pdf = Reopen(context.PrintToPdf());

        // The two elements that show the same resource share an image
        var xobjects = pdf.Pages[0].Resources!.Get<PdfDictionary>(PdfName.Create("XObject"))!;
        Assert.Equal(3, xobjects.Keys.Count());
        AssertRendersAsTheRasterizer(context, pdf);
        using var page = PdfRenderer.RenderPage(pdf.Pages[0], new PdfRenderOptions { Dpi = 96, UseSystemFonts = false });
        Assert.Equal(new Rgba32(255, 0, 0, 255), page.Frames[0][30, 20]);
        Assert.Equal(new Rgba32(0, 0, 255, 255), page.Frames[0][90, 20]);

        void Fill(string id, string color)
        {
            var canvas = Assert.IsType<HtmlCanvasElement>(context.Document.GetElementById(id));
            var drawing = Assert.IsType<CanvasRenderingContext2D>(canvas.GetContext("2d"));
            drawing.FillStyle = color;
            drawing.FillRect(0, 0, 60, 40);
        }
    }

    [Theory]
    [InlineData("linear-gradient(90deg, yellow, rgba(0, 0, 255, 0.2))")]
    [InlineData("linear-gradient(90deg, rgba(255, 0, 0, 0.9), rgba(0, 0, 255, 0.1))")]
    [InlineData("linear-gradient(90deg, rgba(255, 0, 0, 0.01), lime, transparent, blue)")]
    [InlineData("repeating-linear-gradient(90deg, rgba(255, 0, 0, 0.9) 0, rgba(0, 0, 255, 0.1) 100px)")]
    [InlineData("radial-gradient(circle, yellow, rgba(0, 0, 255, 0.2))")]
    public void PrintToPdf_GradientsAreInterpolatedPremultiplied(string gradient)
    {
        var context = _pages.Load(PageStyle + "<div style='height: 150px; background: " + gradient + "'></div>");

        AssertColorsOfTheRasterizer(context, tolerance: 3);
    }

    [Theory]
    [InlineData("linear-gradient(90deg, red 60px, blue 60px)")]
    [InlineData("repeating-linear-gradient(90deg, red 0 20px, blue 20px 40px)")]
    public void PrintToPdf_TheHardStopsOfAGradientHaveDifferentBounds(string gradient)
    {
        var context = _pages.Load(PageStyle + "<div style='height: 150px; background: " + gradient + "'></div>");

        var content = System.Text.Encoding.Latin1.GetString(context.PrintToPdf().ToByteArray(new PdfSaveOptions { CompressStreams = false, UseObjectStreams = false }));

        var start = content.IndexOf("/Bounds", StringComparison.Ordinal);
        var bounds = content[start..].Split('[', ']')[1].Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(value => double.Parse(value, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        Assert.True(bounds.Length >= 2);
        Assert.Equal(bounds.Distinct().Order(), bounds);
        AssertColorsOfTheRasterizer(context, tolerance: 3);
    }

    [Fact]
    public void PrintToPdf_GradientsOfSvgAreNotInterpolatedPremultiplied()
    {
        var context = _pages.Load(PageStyle + "<svg width=200 height=150 style='display: block'><linearGradient id=g><stop offset=0 stop-color=yellow /><stop offset=1 stop-color=blue stop-opacity=0.2 /></linearGradient><rect width=200 height=150 fill='url(#g)' /></svg>");

        AssertColorsOfTheRasterizer(context, tolerance: 3);
    }

    [Theory]
    [InlineData("repeat", "x1=-30 x2=10")]
    [InlineData("reflect", "x1=-30 x2=10")]
    [InlineData("reflect", "x1=-70 x2=-30")]
    [InlineData("reflect", "x1=0 x2=300")]
    [InlineData("reflect", "x1=-300 x2=0")]
    public void PrintToPdf_RepeatedGradientsOfSvgHaveTheColorsOfTheRasterizer(string spread, string line)
    {
        var context = _pages.Load(PageStyle + $"<svg width=200 height=150 style='display: block'><linearGradient id=g gradientUnits=userSpaceOnUse {line} spreadMethod={spread}><stop offset=0.1 stop-color=red /><stop offset=0.4 stop-color=yellow stop-opacity=0.3 /><stop offset=0.4 stop-color=lime /><stop offset=0.8 stop-color=blue stop-opacity=0.8 /></linearGradient><rect width=200 height=150 fill='url(#g)' /></svg>");

        AssertColorsOfTheRasterizer(context, tolerance: 3);
    }

    // One function for the colors and one for the alphas. A repeated gradient has other functions, which refer to them, for each
    // number of periods: the shapes have the same one
    [Theory]
    [InlineData("<linearGradient id=g>", "", 1)]
    [InlineData("<linearGradient id=g>", "stop-opacity=0.5", 2)]
    [InlineData("<radialGradient id=g>", "stop-opacity=0.5", 2)]
    [InlineData("<linearGradient id=g x2=0.25 spreadMethod=repeat>", "", 2)]
    [InlineData("<linearGradient id=g x2=0.25 spreadMethod=repeat>", "stop-opacity=0.5", 4)]
    [InlineData("<linearGradient id=g x2=0.25 spreadMethod=reflect>", "stop-opacity=0.5", 4)]
    public void PrintToPdf_TheShapesShareTheFunctionsOfTheirGradient(string gradient, string opacity, int expected)
    {
        var svg = gradient + $"<stop offset=0 stop-color=red /><stop offset=0.3 stop-color=lime {opacity} /><stop offset=1 stop-color=blue /></{gradient[1..15]}>";

        var single = CountFunctions(1);
        var many = CountFunctions(40);

        Assert.Equal(expected, single.Stitching);
        Assert.Equal(single, many);

        (int Stitching, int Exponential) CountFunctions(int shapeCount)
        {
            // The shapes are on two pages, painted one after the other
            var shapes = string.Concat(Enumerable.Range(0, shapeCount).Select(i => $"<rect x={i % 10 * 16} y={i / 10 * 70} width=16 height=16 fill='url(#g)' />"));
            var context = _pages.Load(PageStyle + $"<svg width=200 height=300 style='display: block'>{svg}{shapes}</svg>");
            var pdf = context.PrintToPdf();
            Assert.Equal(2, pdf.Pages.Count);
            return CountPdfFunctions(pdf);
        }
    }

    [Fact]
    public void PrintToPdf_TheBoxesShareTheFunctionsOfTheirGradient()
    {
        // The boxes have several sizes
        var boxes = string.Concat(Enumerable.Range(1, 20).Select(i => $"<div style='width: {i * 5}px; height: 7px; background: linear-gradient(90deg, red, rgba(0, 0, 255, 0.2) 30%, lime)'></div>"));
        var context = _pages.Load(PageStyle + boxes);

        Assert.Equal(2, CountPdfFunctions(context.PrintToPdf()).Stitching);
    }

    private static (int Stitching, int Exponential) CountPdfFunctions(PdfDocument document)
    {
        var content = System.Text.Encoding.Latin1.GetString(document.ToByteArray(new PdfSaveOptions { CompressStreams = false, UseObjectStreams = false }));
        return (content.Split("/FunctionType 3").Length - 1, content.Split("/FunctionType 2").Length - 1);
    }

    // The PDF viewers of macOS clip the group of a soft mask to the numbers of the page box: in other coordinates than those of
    // the page, the gradients of its right and of its bottom are opaque
    [Theory]
    [InlineData("")]
    [InlineData("transform: scale(0.5) rotate(20deg)")]
    [InlineData("opacity: 0.5")]
    public void PrintToPdf_TheMaskOfATransparentGradientIsInTheCoordinatesOfThePage(string style)
    {
        var context = _pages.Load(PageStyle + "<div style='position: absolute; left: 150px; top: 100px; width: 40px; height: 40px; background: linear-gradient(transparent, blue); " + style + "'></div>");

        var pdf = Reopen(context.PrintToPdf());

        var resources = pdf.Pages[0].Resources!;
        if (resources.Get<PdfDictionary>(PdfName.Create("XObject")) is { } forms)
        {
            resources = forms.Get<PdfStream>(Assert.Single(forms.Keys))!.Dictionary.Get<PdfDictionary>(PdfName.Create("Resources"))!;
        }

        var states = resources.Get<PdfDictionary>(PdfName.Create("ExtGState"))!;
        var mask = Assert.Single(states.Keys.Select(key => states.Get<PdfDictionary>(key)!.Get<PdfDictionary>(PdfName.Create("SMask"))).OfType<PdfDictionary>());
        var box = mask.Get<PdfStream>(PdfName.Create("G"))!.Dictionary.Get<PdfArray>(PdfName.Create("BBox"))!;

        // The page is 150pt x 112.5pt
        Assert.InRange(box.GetNumber(0), 110, 130);
        Assert.InRange(box.GetNumber(1), 0, 30);
        Assert.InRange(box.GetNumber(2), 120, 145);
        Assert.InRange(box.GetNumber(3), 20, 40);
        AssertRendersAsTheRasterizer(context, pdf);
    }

    private static void AssertColorsOfTheRasterizer(BrowsingContext context, int tolerance)
    {
        using var expected = Assert.Single(context.RenderPages());
        using var actual = PdfRenderer.RenderPage(Reopen(context.PrintToPdf()).Pages[0], new PdfRenderOptions { Dpi = 96, UseSystemFonts = false });
        for (var x = 2; x < 198; x += 7)
        {
            var a = expected.Frames[0][x, 75];
            var b = actual.Frames[0][x, 75];
            Assert.True(Math.Abs(a.R - b.R) <= tolerance && Math.Abs(a.G - b.G) <= tolerance && Math.Abs(a.B - b.B) <= tolerance, $"x = {x}: expected {a}, actual {b}");
        }
    }

    [Theory]
    [InlineData("filter: drop-shadow(1px 1px 1px gray)", 28, 18)]
    [InlineData("filter: blur(2px)", 36, 26)]
    [InlineData("filter: grayscale(1)", 26, 16)]
    [InlineData("mask-image: linear-gradient(black, transparent)", 26, 16)]
    [InlineData("transform: perspective(200px) rotateY(20deg)", 26, 18)]
    public void PrintToPdf_RasterizedContentHasTheSizeOfItsPaintedArea(string style, int maxWidth, int maxHeight)
    {
        var context = _pages.Load(PageStyle + "<div style='position: absolute; left: 80px; top: 60px; width: 20px; height: 10px; background: #3366cc; " + style + "'></div>");

        var pdf = Reopen(context.PrintToPdf(options: new PdfPrintOptions { RasterizationScale = 1 }));

        var xobjects = pdf.Pages[0].Resources!.Get<PdfDictionary>(PdfName.Create("XObject"))!;
        var image = Assert.IsType<PdfStream>(xobjects.GetResolved(Assert.Single(xobjects.Keys)));
        Assert.InRange(image.Dictionary.GetInteger(PdfName.Create("Width")), 10, maxWidth);
        Assert.InRange(image.Dictionary.GetInteger(PdfName.Create("Height")), 5, maxHeight);
        AssertRendersAsTheRasterizer(context, Reopen(context.PrintToPdf()));
    }

    [Theory]
    [InlineData("<span style='filter: drop-shadow(3px 3px 0 red)'>one two three four five six seven eight nine ten eleven</span>")]
    [InlineData("<div style='filter: grayscale(1); width: 20px; height: 20px'><div style='position: absolute; left: 150px; top: 100px; width: 40px; height: 40px; background: red'></div></div>")]
    [InlineData("<div style='filter: opacity(0.5)'><div style='position: relative; left: 60px; width: 30px; height: 30px; background: blue; filter: blur(4px) drop-shadow(50px 40px 0 lime)'></div></div>")]
    [InlineData("<div style='filter: opacity(0.5); transform: scale(2); transform-origin: 0 0; width: 20px; height: 20px'><div style='transform: translate(40px, 30px) rotate(30deg); width: 30px; height: 10px; background: blue; box-shadow: 0 0 4px 4px red'></div></div>")]
    [InlineData("<svg width=0 height=0 style='position: absolute'><filter id=f x=0 y=0 width=3 height=3><feFlood flood-color=lime /></filter></svg><div style='width: 40px; height: 30px; filter: url(#f)'></div>")]
    [InlineData("<p style='margin: 60px; font-size: 16px; -webkit-text-stroke: 80px red; filter: blur(1px)'>Hello</p>")]
    [InlineData("<p style='margin: 60px; font-size: 16px; -webkit-text-stroke: 60px red; mask-image: linear-gradient(black, black); mask-clip: no-clip'>Hello</p>")]
    public void PrintToPdf_RasterizedContentIsNotCut(string html)
    {
        var context = _pages.Load(PageStyle + html);

        AssertRendersAsTheRasterizer(context, Reopen(context.PrintToPdf()));
    }

    [Theory]
    [InlineData("<div style='opacity: 0.9999'>", 3000)]
    [InlineData("<div style='opacity: 0.9999'>", 10_000)]
    [InlineData("<div style='overflow: hidden; transform: translate(0, 0) scale(1.0000001)'>", 10_000)]
    public void PrintToPdf_DeeplyNestedElements(string element, int depth)
    {
        var context = _pages.Load(PageStyle + string.Concat(Enumerable.Repeat(element, depth)) + "deep");

        // The size of the stack of a thread of the thread pool on macOS
        PdfDocument? pdf = null;
        Exception? exception = null;
        var thread = new Thread(() => exception = Record.Exception(() => pdf = Reopen(context.PrintToPdf())), maxStackSize: 1536 * 1024);
        thread.Start();
        thread.Join();

        Assert.Null(exception);
        Assert.Single(pdf!.Pages);
    }

    [Fact]
    public void PrintToPdf_LinksToNamedAnchors()
    {
        var context = _pages.Load(PageStyle + """
            <a href="#%0A">1</a> <a href="#a%22b">2</a> <a href="#c%5Cd">3</a> <a href="#e%0Af">4</a> <a href="#missing%0A">5</a> <a href="#caf%C3%A9">6</a>
            <a name="a&quot;b">x</a> <a name="c\d">x</a> <a name="e&#10;f">x</a> <a name="café">x</a>
            """);

        var pdf = Reopen(context.PrintToPdf());

        // The links without target have no destination: they are not annotations
        var links = pdf.Pages[0].Annotations.OfType<PdfLinkAnnotation>().ToList();
        Assert.Equal(["2", "3", "4", "6"], links.Select(link => link.Contents));
        Assert.All(links, link => Assert.NotNull(link.Destination));
    }

    [Fact]
    public void PrintToPdf_LinksAreAnnotations()
    {
        var context = _pages.Load("""
            <style>@page { size: 200px 300px; margin: 0 }</style>
            <p style='margin: 0'><a href='https://example.org/page'>External</a> and <a href='#target'>internal</a></p>
            <p style='margin: 0'><a href='other.html'>Relative</a></p>
            <div style='height: 200px'></div>
            <h2 id=target style='margin: 0; font-size: 10px'>Target</h2>
            """);

        var pdf = Reopen(context.PrintToPdf());
        var links = pdf.Pages[0].Annotations.OfType<PdfLinkAnnotation>().ToList();

        Assert.Equal(3, links.Count);
        Assert.Equal(new Uri("https://example.org/page"), links[0].Uri);
        Assert.Equal("External", links[0].Contents);
        Assert.NotNull(links[1].Destination);
        Assert.Equal(new Uri("https://example.com/other.html"), links[2].Uri);

        // The rectangle of the first link covers its text (Ahem: 8 glyphs of 10px at the top-left of the page)
        var rect = links[0].Rectangle;
        Assert.Equal(0, rect.Left, 1);
        Assert.Equal(80 * 0.75, rect.Right, 1);
        Assert.Equal(300 * 0.75, rect.Top, 1);
    }

    [Fact]
    public void PrintToPdf_DeeplyNestedElements_DoNotOverflowTheStack()
    {
        // The layout of an SVG image has no box for its groups: the recursion of the structure tree is the deepest one
        const int Depth = 20_000;
        var context = _pages.Load($"<svg width=50 height=50>{string.Concat(Enumerable.Repeat("<g>", Depth))}<rect width=10 height=10 />{string.Concat(Enumerable.Repeat("</g>", Depth))}</svg>");

        Assert.Single(Reopen(context.PrintToPdf()).Pages);
    }

    [Fact]
    public void PrintToPdf_LinksToEmptyAnchors()
    {
        // The anchors paint nothing: the links go to the content after them, on the second page, or to no place after the last content
        var context = _pages.Load("""
            <style>@page { size: 200px 300px; margin: 0 } p { margin: 0 }</style>
            <p><a href='#before'>1</a> <a href='#inside'>2</a> <a href='#named'>3</a> <a href='#hidden'>4</a> <a href='#last'>5</a></p>
            <a id=before></a>
            <p style='break-before: page'><span id=inside></span>Text</p>
            <a name=named></a><div id=hidden style='display: none'>Hidden</div>
            <p>End</p><a id=last></a>
            """);

        var pdf = Reopen(context.PrintToPdf());
        var links = pdf.Pages[0].Annotations.OfType<PdfLinkAnnotation>().ToList();

        Assert.Equal(["1", "2", "3", "4"], links.Select(link => link.Contents));
        Assert.All(links, link => Assert.Equal(1, pdf.Pages.IndexOf(link.Destination!.Page)));
        Assert.Equal(links[0].Destination!.Top, links[1].Destination!.Top);
        Assert.Equal(links[2].Destination!.Top, links[3].Destination!.Top);
        Assert.True(links[0].Destination!.Top > links[2].Destination!.Top);
    }

    [Fact]
    public void PrintToPdf_AnchorCallback()
    {
        var context = _pages.Load("""
            <style>@page { size: 200px 300px; margin: 0 } p { margin: 0 }</style>
            <p id=first>First</p><a name=named></a><a name=first></a>
            <p id='été 1' style='break-before: page'>Second</p><p id=first>Duplicate</p>
            <a id=last></a>
            """);

        var anchors = new List<(string Name, int Page, double? Top)>();
        PdfDocument? document = null;
        var destinations = new List<(string Name, PdfDestination Destination)>();
        document = context.PrintToPdf(options: new PdfPrintOptions { AnchorCallback = (name, destination) => destinations.Add((name, destination)) });
        foreach (var (name, destination) in destinations)
        {
            anchors.Add((name, document.Pages.IndexOf(destination.Page), destination.Top));
        }

        Assert.Equal([("first", 0, 225), ("été 1", 1, 225), ("named", 1, 225)], anchors);
    }

    [Fact]
    public void PrintToPdf_PrintOptionsOfPlaywright()
    {
        // Three pages: the second and the third ones are printed, in landscape, scaled; the link to the heading of the third page is
        // kept, the one to the first page (not printed) is not
        var context = _pages.Load("""
            <style>@page { margin: 0 } div { height: 100px; break-after: page }</style>
            <div><h2 id=first style='margin: 0; font-size: 10px'>First</h2></div>
            <div><a href='#first'>first</a> <a href='#third'>third</a></div>
            <div><h2 id=third style='margin: 0; font-size: 10px'>Third</h2></div>
            """);

        var pdf = Reopen(context.PrintToPdf(new PrintOptions { PageWidth = 200, PageHeight = 300, Landscape = true, Scale = 0.5, PageRanges = "2-3" }));

        Assert.Equal(2, pdf.Pages.Count);
        var page = pdf.Pages[0];
        Assert.Equal(300 * 0.75, page.MediaBox.Width, 1);
        Assert.Equal(200 * 0.75, page.MediaBox.Height, 1);
        var link = Assert.Single(page.Annotations.OfType<PdfLinkAnnotation>());
        Assert.Equal("third", link.Contents);
    }

    [Fact]
    public void PrintToPdf_MaxPages()
    {
        // Three pages, the first one with a fixed box that is repeated on the others
        var context = _pages.Load(PageStyle + "<body style='margin: 0'><div style='position: fixed'>x</div><div style='height: 400px'></div>");

        var exception = Assert.Throws<InvalidOperationException>(() => context.PrintToPdf(new PrintOptions { MaxPages = 2 }));
        Assert.Contains("more than 2 pages", exception.Message, StringComparison.Ordinal);

        // The pages are counted before the ranges select some of them
        Assert.Throws<InvalidOperationException>(() => context.PrintToPdf(new PrintOptions { MaxPages = 2, PageRanges = "1" }));

        Assert.Equal(3, context.PrintToPdf(new PrintOptions { MaxPages = 3 }).Pages.Count);
        Assert.Equal(3, context.PrintToPdf().Pages.Count);
        Assert.Throws<ArgumentException>(() => context.PrintToPdf(new PrintOptions { MaxPages = 0 }));
    }

    [Fact]
    public void PrintToPdf_HeadingsAreTheOutline()
    {
        var context = _pages.Load(PageStyle + "<h1>One</h1><h2>One.A</h2><h2>One.B</h2><h1>Two</h1><h3>Two.A.1</h3>");

        var pdf = Reopen(context.PrintToPdf());

        Assert.Equal(["One", "Two"], pdf.Outlines.Select(item => item.Title));
        Assert.Equal(["One.A", "One.B"], pdf.Outlines[0].Children.Select(item => item.Title));
        Assert.Equal(["Two.A.1"], pdf.Outlines[1].Children.Select(item => item.Title));
    }

    [Fact]
    public void PrintToPdf_StructureTreeOfTheElements()
    {
        _pages.Resources["/a.png"] = (TestPages.CreatePng(1, 1, new Rgba32(255, 0, 0, 255)), "image/png");
        var context = _pages.Load("""
            <style>@page { size: 300px 400px; margin: 0 }</style>
            <h1>Title</h1>
            <p>Some <em>text</em> <a href='https://example.org/'>link</a></p>
            <ul><li>First</li><li>Second</li></ul>
            <table><tr><th>H</th><td>D</td></tr></table>
            <img src='/a.png' alt='A red dot' width=10 height=10>
            <img src='/a.png' alt='' width=10 height=10>
            <div aria-hidden=true>Hidden</div>
            """);

        var pdf = Reopen(context.PrintToPdf());
        var root = Assert.Single(pdf.StructureTree.Elements);

        Assert.Equal("Document", root.Type);
        Assert.Equal(["H1", "P", "L", "Table", "Figure"], root.Children.Select(element => element.Type));
        Assert.Equal(["Link"], root.Children[1].Children.Select(element => element.Type));
        Assert.Equal(["LI", "LI"], root.Children[2].Children.Select(element => element.Type));
        Assert.Equal(["LBody"], root.Children[2].Children[0].Children.Select(element => element.Type));
        Assert.Equal(["TH", "TD"], root.Children[3].Children.Single(element => element.Type is "TR" or "TBody").Children.SelectMany(element => element.Type == "TR" ? element.Children : [element]).Select(element => element.Type));
        Assert.Equal("A red dot", root.Children[4].AlternateDescription);

        // The decorative image and the hidden element are artifacts: the text of the page is the text of the structure
        var content = System.Text.Encoding.Latin1.GetString(pdf.Pages[0].GetContentData());
        Assert.Contains("/Artifact", content, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<p>Before <a href='https://example.org/'>link</a> after</p>")]
    [InlineData("<p>Before <code>code</code> middle <q>quote</q> after</p>")]
    [InlineData("<ul><li>Parent<ul><li>Child</li></ul>Tail</li><li>Next</li></ul>")]
    [InlineData("Start<div>Intro<p>Paragraph</p>Outro</div>End")]
    [InlineData("<div style='columns: 2; column-fill: auto; height: 60px'><p>Left <a href='https://example.org/'>link</a> text</p><table style='break-before: column'><tr><th>H</th></tr><tr><td>One <code>code</code> two</td></tr></table></div>")]
    public void PrintToPdf_StructureIsInTheOrderOfTheContent(string html)
    {
        // Nothing is positioned: the content is painted in the order it is read
        var context = _pages.Load(PageStyle + html);

        var report = PdfAccessibilityInspector.Inspect(Reopen(context.PrintToPdf()));

        Assert.DoesNotContain(PdfAccessibilityIssueKind.ReadingOrder, report.Issues.Select(issue => issue.Kind));
    }

    [Fact]
    public void PrintToPdf_RowsOfATableAreWrittenFromTheirOrigin()
    {
        var rows = string.Concat(Enumerable.Range(0, 5).Select(row => "<tr>" + string.Concat(Enumerable.Range(0, 5).Select(column => $"<td>{(char)('a' + row)}{column}</td>")) + "</tr>"));
        var context = _pages.Load(PageStyle + "<style>table { border-collapse: collapse; font: 10px/1 Ahem } td { border: 1px solid black; padding: 2px } tr { height: 20px }</style><table>" + rows + "</table><p>Last</p>");

        var pdf = Reopen(context.PrintToPdf());

        // The texts of the cells of a column have the same coordinates in each row, and the color and the font are not repeated
        var lines = Encoding.Latin1.GetString(pdf.Pages[0].GetContentData()).Split('\n');
        Assert.Equal(5, lines.Where(line => line.EndsWith(" 0 Tm", StringComparison.Ordinal)).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(25, lines.Count(line => line.EndsWith(" 0 Tm", StringComparison.Ordinal)));
        Assert.True(lines.Count(line => line.EndsWith(" Tf", StringComparison.Ordinal)) <= 6);

        // The origin does not change what is read
        var words = pdf.Pages[0].ExtractText().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal([.. Enumerable.Range(0, 25).Select(i => $"{(char)('a' + (i / 5))}{i % 5}"), "Last"], words);
        var cells = Descendants(pdf.StructureTree.Elements).Where(element => element.Type is "TD").ToArray();
        Assert.Equal(25, cells.Length);
        Assert.All(cells, cell => Assert.IsType<PdfInteger>(cell.Dictionary[PdfName.Create("K")]));
        Assert.DoesNotContain(PdfAccessibilityInspector.Inspect(pdf).Issues, issue => issue.Kind is PdfAccessibilityIssueKind.UntaggedContent or PdfAccessibilityIssueKind.ReadingOrder);
    }

    [Fact]
    public void PrintToPdf_LineOfSeveralTextsStaysOneMarkedContent()
    {
        // The line has as many texts as a row, but they are the start of the content of one element
        var context = _pages.Load(PageStyle + "<p style='font: 10px/1 Ahem; margin: 0; width: 100px'><b>a</b> <i>b</i> <b>c</b> <i>d</i> <b>e</b> <i>f</i> <b>g</b> <i>h</i></p>");

        var pdf = Reopen(context.PrintToPdf());

        Assert.All(Descendants(pdf.StructureTree.Elements).Where(element => element.Children.Count == 0), element => Assert.Single(GetKids(element)));
    }

    [Fact]
    public void PrintToPdf_RowWithTextDrawnAsPaths()
    {
        // A character that no font has is drawn as a path, with an invisible text, in the middle of a row
        var context = _pages.Load(PageStyle + "<style>table { font: 10px/1 Ahem } td { padding: 2px }</style><table style='margin-top: 60px'><tr><td>a</td><td>b</td><td>\U000F0000</td><td>c</td><td>d</td></tr></table>");

        var pdf = Reopen(context.PrintToPdf());

        AssertRendersAsTheRasterizer(context, pdf);
        var text = pdf.Pages[0].ExtractText();
        Assert.Contains("\U000F0000", text, StringComparison.Ordinal);
        Assert.Single(text.Trim().Split('\n'));
    }

    [Fact]
    public void PrintToPdf_PositionedTextIsReadAtItsPlaceInTheDocument()
    {
        var context = _pages.Load(PageStyle + "<p>Before <span style='position: relative'>positioned</span> after</p>");

        var pdf = Reopen(context.PrintToPdf());

        // The positioned text is painted last, and read between the two other texts, which are not one sequence
        var paragraph = Assert.Single(Assert.Single(pdf.StructureTree.Elements).Children);
        var kids = Assert.IsType<PdfArray>(paragraph.Dictionary[PdfName.Create("K")]);
        Assert.Equal([0, 2, 1], kids.Select(GetMarkedContentIdentifier));
    }

    [Theory]
    [InlineData("p::after { content: url(/a.png) }", new[] { 0, -1, 2 })]
    [InlineData("p::after { content: ''; display: inline-block; width: 10px; height: 10px; background: url(/a.png) no-repeat }", new[] { 0, -1, 2, 3 })]
    [InlineData("p::before { content: url(/a.png) }", new[] { 0, -1, 2 })]
    public void PrintToPdf_GeneratedImagesAreReadAtTheirPlace(string style, int[] expected)
    {
        _pages.Resources["/a.png"] = (TestPages.CreatePng(1, 1, new Rgba32(255, 0, 0, 255)), "image/png");
        var context = _pages.Load(PageStyle + "<style>" + style + "</style><p>Text <code>code</code> end</p>");

        var pdf = Reopen(context.PrintToPdf());

        // The first text, the Code element (-1), the last text: an image is in the marked content of the text it is beside, or
        // after it for a background, whose clip starts another marked content
        var paragraph = Assert.Single(Assert.Single(pdf.StructureTree.Elements).Children);
        var kids = Assert.IsType<PdfArray>(paragraph.Dictionary[PdfName.Create("K")]);
        Assert.Equal(expected, kids.Select(GetMarkedContentIdentifier));
    }

    [Fact]
    public void PrintToPdf_PartsOfABidirectionalTextAreReadInTheirOrder()
    {
        // The three parts of the text are painted from left to right: the last one first
        var context = _pages.Load(PageStyle + "<p dir=rtl style='font-family: sans-serif'>\u05D0\u05D1\u05D2 abc \u05D3\u05D4\u05D5</p>");

        var pdf = Reopen(context.PrintToPdf());

        var paragraph = Assert.Single(Assert.Single(pdf.StructureTree.Elements).Children);
        var kids = Assert.IsType<PdfArray>(paragraph.Dictionary[PdfName.Create("K")]);
        Assert.Equal([2, 1, 0], kids.Select(GetMarkedContentIdentifier));
    }

    [Fact]
    public void PrintToPdf_ElementsOfATranslucentGroup()
    {
        var context = _pages.Load(PageStyle + "<div style='opacity: 0.5; background: yellow'><h1>Title</h1><p>Text</p></div>");

        var pdf = Reopen(context.PrintToPdf());

        var group = Assert.Single(Assert.Single(pdf.StructureTree.Elements).Children);
        Assert.Equal(["H1", "P"], group.Children.Select(element => element.Type));
        Assert.All(group.Children, element => Assert.True(GetMarkedContentIdentifier(Assert.Single(GetKids(element))) >= 0));
        Assert.DoesNotContain(PdfAccessibilityIssueKind.UntaggedContent, PdfAccessibilityInspector.Inspect(pdf).Issues.Select(issue => issue.Kind));
    }

    [Fact]
    public void PrintToPdf_ScopeOfTheHeaderCells()
    {
        var context = _pages.Load(PageStyle + "<table><tr><th>Name</th><th>Value</th></tr><tr><th>A</th><td>1</td></tr><tr><th scope=col>B</th><td>2</td></tr></table>");

        var pdf = Reopen(context.PrintToPdf());

        var table = Assert.Single(Assert.Single(pdf.StructureTree.Elements).Children);
        var headers = table.Children.SelectMany(body => body.Children).SelectMany(row => row.Children).Where(cell => cell.Type == "TH");
        Assert.Equal(["Column", "Column", "Row", "Column"], headers.Select(cell => Assert.IsType<PdfName>(cell.GetAttribute("Table", "Scope")).Value));
    }

    [Theory]
    [InlineData("<table><tr><th></th><th>A</th></tr><tr><th>B</th><td></td></tr><tr><td></td><td></td></tr></table>", "Table(TBody(TR(TH TH) TR(TH TD) TR(TD TD)))")]
    [InlineData("<table><tr><td>A</td><td aria-hidden=true>B</td><td style='display: none'></td></tr><tr style='display: none'><td></td></tr></table>", "Table(TBody(TR(TD TD)))")]
    [InlineData("<table role=presentation><caption>C</caption><tr><td><h1>A</h1></td><td>B</td></tr></table>", "Div Div(H1) Div")]
    [InlineData("<table role=none><tr><td><table><tr><td>A</td></tr></table></td></tr></table>", "Div(Table(TBody(TR(TD))))")]
    [InlineData("<div role=table><div><div role=rowgroup><div role=row><span role=columnheader>A</span></div></div></div><div role=row><span role=cell>B</span></div></div>", "Table(TBody(TR(TH)) TR(TD))")]
    [InlineData("<div role=list><div><div role=listitem>A</div></div></div>", "L(LI(LBody))")]
    [InlineData("<div role=listitem>A</div><div role=cell>B</div><div role=row>C</div><ul role=none><li>D</li></ul>", "Div Div Div")]
    [InlineData("<div role=heading aria-level=3>A</div><div role=heading>B</div><div role=heading aria-level=8>C</div><h1 role=presentation>D</h1><h4 role=unknown>E</h4>", "H3 H2 H6 H4")]
    [InlineData("<div role=navigation>A</div><div role=article>B</div><div role=img aria-label=C>x<h2>y</h2></div><span role=math aria-label=D>a</span>", "Sect Art Figure Formula")]
    [InlineData("<p>A <ruby>b<rt>1</rt>c<b>d</b><rp>(</rp><rt>2</rt><rp>)</rp></ruby></p>", "P(Ruby(RB RT) Ruby(RB RT))")]
    [InlineData("<p><ruby><rb>a</rb><rt>1</rt></ruby> <ruby><a href='https://example.org/'>b</a><rt>2</rt></ruby></p>", "P(Ruby(RB RT) Ruby(RB(Link) RT))")]
    [InlineData("<ruby>a<span>b<rt>1</rt></span></ruby>", "Ruby(RB)")]
    [InlineData("<ruby>a<rtc><rt>1</rt></rtc></ruby>", "Ruby(RB RT)")]
    [InlineData("<iframe srcdoc='<h1>A</h1><p>B <a href=https://example.org/>C</a></p><img alt=D src=/x.png>'></iframe><p>E</p>", "Div(H1 P(Link) Figure) P")]
    [InlineData("<div role=table><h2>A</h2><div role=row><div role=cell>B</div><h3>C</h3>D</div></div>", "Table(TR(TD(H2) TD) TR(TD TD(H3)))")]
    [InlineData("<ul>A<p>B</p><li>C</li><h2>D</h2></ul>", "L(LI(LBody(P)) LI(LBody) LI(LBody(H2)))")]
    [InlineData("<table><caption>A</caption><caption>B</caption><thead><tr><th>C</th></tr></thead><thead><tr><th>D</th></tr></thead><tfoot><tr><td>E</td></tr></tfoot></table>", "Table(Caption TR(TD(Caption)) THead(TR(TH)) TBody(TR(TH)) TFoot(TR(TD)))")]
    [InlineData("<table><thead><tr><th>A</th></tr></thead></table>", "Table(TBody(TR(TH)))")]
    [InlineData("<table><thead><tr><th>A</th></tr></thead><tfoot><tr><td>B</td></tr></tfoot></table>", "Table(TBody(TR(TH)) TFoot(TR(TD)))")]
    [InlineData("<iframe aria-hidden=true srcdoc='<h1>A</h1>'></iframe><p>B</p>", "P")]
    [InlineData("<p>A <img alt=B width=20 height=20 src='data:image/svg+xml,<svg xmlns=\"http://www.w3.org/2000/svg\"><rect width=\"9\" height=\"9\"/></svg>'></p>", "P(Figure)")]
    [InlineData("<p style='width: 20px; height: 20px; background: url(\"data:image/svg+xml,<svg xmlns=%27http://www.w3.org/2000/svg%27><rect width=%279%27 height=%279%27/></svg>\")'></p>", "")]
    [InlineData("<object aria-label=A data='data:image/svg+xml,<svg xmlns=\"http://www.w3.org/2000/svg\"><rect width=\"9\" height=\"9\"/></svg>'></object>", "Figure")]
    [InlineData("<svg width=90 height=20><text y=9>A <a href='https://example.org/'>B</a> C</text><a href='https://example.org/'><rect width=9 height=9 /></a></svg>", "Figure(Link Link)")]
    [InlineData("<table><tr><td>A</td><td>B</td><td>C</td></tr><tr><td>D</td></tr><tr><td colspan=9>E</td></tr></table>", "Table(TBody(TR(TD TD TD) TR(TD TD) TR(TD)))")]
    [InlineData("<style>@page { margin: 20px; @top-center { content: 'Header' } @bottom-center { content: counter(page) } }</style><p>A</p>", "P")]
    [InlineData("<canvas width=20 height=20>A <b>B</b></canvas><object data='/none'><p>C</p></object>", "P")]
    public void PrintToPdf_StructureTypes(string html, string expected)
    {
        var context = _pages.Load(PageStyle + html);

        var pdf = Reopen(context.PrintToPdf());

        Assert.Equal(expected, Format(Assert.Single(pdf.StructureTree.Elements).Children));

        static string Format(IEnumerable<PdfStructureElement> elements)
            => string.Join(' ', elements.Select(element => element.Type + (element.Children.Count > 0 ? "(" + Format(element.Children) + ")" : "")));
    }

    [Theory]
    [InlineData("<table><tr><td>A</td><td>B</td><td>C</td></tr><tr><td>D</td></tr><tr><td colspan=9>E</td></tr></table>", "1x1 1x1 1x1 1x1 1x2 1x3")]
    [InlineData("<table><tr><td rowspan=9>A</td><td>B</td></tr><tr><td>C</td></tr></table>", "2x1 1x1 1x1")]
    [InlineData("<table><tr><td rowspan=0>A</td><td>B</td></tr><tr><td>C</td></tr></table>", "2x1 1x1 1x1")]
    [InlineData("<table><thead><tr><td rowspan=2>A</td><td>B</td></tr></thead><tbody><tr><td>C</td><td>D</td></tr></tbody></table>", "1x1 1x1 1x1 1x1")]
    [InlineData("<table><tr><td>A</td><td rowspan=2>B</td></tr><tr><td colspan=2>C</td></tr></table>", "1x1 2x1 1x1")]
    [InlineData("<table><tr><td colspan=2>A</td></tr><tr><td colspan=2>B</td></tr></table>", "1x2 1x2")]
    [InlineData("<table><tr><td colspan=2>A</td></tr><tr><td>B</td></tr></table>", "1x1 1x1")]
    public void PrintToPdf_SpansOfTheCellsStayInTheTable(string html, string expected)
    {
        var context = _pages.Load(PageStyle + html);

        var pdf = Reopen(context.PrintToPdf());

        Assert.Equal(expected, string.Join(' ', Descendants(pdf.StructureTree.Elements).Where(element => element.Type is "TD").Select(cell => GetSpan(cell, "RowSpan") + "x" + GetSpan(cell, "ColSpan"))));

        static string GetSpan(PdfStructureElement cell, string name) => cell.GetAttribute("Table", name) is PdfInteger value ? value.Value.ToString(CultureInfo.InvariantCulture) : "1";
    }

    // The structure of a table has at most the number of columns of the layout, so the time of a row does not grow with the spans of the table
    [Fact(DisableParallelization = true)]
    public void PrintToPdf_ManyCellsWithSpans_TakesALinearTime()
    {
        var context = _pages.Load(PageStyle + "<table>" + string.Concat(Enumerable.Repeat("<tr><td colspan=1000 rowspan=65534>a", 4_000)) + "</table>");

        var pdf = WebPlatform.Tests.CpuTimeBudget.Run("Printing the table", TimeSpan.FromSeconds(6), () => context.PrintToPdf());

        Assert.Equal(4_000, Descendants(pdf.StructureTree.Elements).Count(element => element.Type is "TR"));
    }

    [Fact(DisableParallelization = true)]
    public void PrintToPdf_ManyLinksWithoutTarget_TakesALinearTime()
    {
        var context = _pages.Load(PageStyle + "<a name=y>y</a> <a name=y>z</a> <a href='#y'>first</a> " + string.Concat(Enumerable.Repeat("<a href='#x'>a</a> ", 40_000)));

        var pdf = WebPlatform.Tests.CpuTimeBudget.Run("Printing the links", TimeSpan.FromSeconds(8), () => context.PrintToPdf());

        Assert.Equal("first", Assert.Single(pdf.Pages.SelectMany(page => page.Annotations).OfType<PdfLinkAnnotation>(), link => link.Destination is not null).Contents);
    }

    [Theory]
    [InlineData("a", 3_000, 3_000)]
    [InlineData("a", 10_000, 4_096)]
    [InlineData("\U0001F600", 5_000, 4_096)]
    [InlineData("\U0001F600aaa", 5_000, 4_095)]
    public void PrintToPdf_LongLink_HasTheStartOfItsName(string text, int count, int expectedLength)
    {
        var name = string.Concat(Enumerable.Repeat(text, count));
        var context = _pages.Load(PageStyle + $"<a href='https://example.com/' aria-label='{name}'>x</a>");

        var pdf = Reopen(context.PrintToPdf());

        Assert.Equal(name[..expectedLength], Assert.Single(pdf.Pages[0].Annotations.OfType<PdfLinkAnnotation>()).Contents);
    }

    [Theory]
    [InlineData("p::before { content: 'X' / 'Warning' }", "Span:Warning")]
    [InlineData("p::after { content: 'X' / 'Warning'; text-shadow: 1px 1px red; text-decoration: underline }", "Span:Warning")]
    [InlineData("p::before { content: 'X Y Z X Y Z X Y Z X Y Z X Y Z X Y Z' / 'Warning' }", "Span:Warning")]
    [InlineData("p::before { content: url(/a.png) / 'Warning' }", "Figure:Warning")]
    [InlineData("p::before { content: url(/a.svg) / 'Warning' }", "Figure:Warning")]
    [InlineData("p { counter-increment: c } p::before { content: 'X' / 'Step ' counter(c) }", "Span:Step 1")]
    [InlineData("p { filter: grayscale(1) } p::before { content: 'X' / 'Warning' }", "Span:Warning")]
    [InlineData("p::before { content: 'X' / '' }", "")]
    [InlineData("p::before { content: url(/a.png) / '' }", "")]
    [InlineData("p::before { content: 'X' }", "")]
    public void PrintToPdf_AlternateTextOfTheGeneratedContent(string style, string expected)
    {
        _pages.Resources["/a.png"] = (TestPages.CreatePng(1, 1, new Rgba32(255, 0, 0, 255)), "image/png");
        _pages.Resources["/a.svg"] = ("<svg xmlns='http://www.w3.org/2000/svg' width='9' height='9'><rect width='9' height='9'/></svg>"u8.ToArray(), "image/svg+xml");
        var context = _pages.Load(PageStyle + "<style>" + style + "</style><p>Text</p>");

        var pdf = Reopen(context.PrintToPdf());

        var paragraph = Assert.Single(Assert.Single(pdf.StructureTree.Elements).Children);
        Assert.Equal("P", paragraph.Type);
        Assert.Equal(expected, string.Join(' ', paragraph.Children.Select(element => element.Type + ":" + element.AlternateDescription)));
        Assert.DoesNotContain(PdfAccessibilityIssueKind.UntaggedContent, PdfAccessibilityInspector.Inspect(pdf).Issues.Select(issue => issue.Kind));
    }

    [Theory]
    [InlineData("<p>A <span lang=fr>B</span> <i lang=en>C</i></p>", "P(Span:fr)")]
    [InlineData("<p>A <a lang=fr href='https://example.org/'>B</a></p>", "P(Link:fr)")]
    [InlineData("<center lang=fr><p>A <span lang=fr>B</span> <span lang=en>C</span></p></center>", "P:fr(Span:en)")]
    [InlineData("<table><tbody><tr lang=fr><td>A</td><td lang=en>B</td></tr></tbody></table>", "Table(TBody(TR:fr(TD TD:en)))")]
    [InlineData("<iframe srcdoc='<html lang=fr><p>A</p><p lang=en>B</p></html>'></iframe>", "Div(P:fr P)")]
    [InlineData("<ul><li><span lang=fr>A</span></li></ul>", "L(LI(LBody(Span:fr)))")]
    [InlineData("<p>A <span aria-hidden=true lang=fr><a href='https://example.org/'>B</a></span> <a aria-hidden=true href='https://example.org/'>C</a></p>", "P(Link:fr Link)")]
    public void PrintToPdf_LanguageOfTheStructureElements(string html, string expected)
    {
        var context = _pages.Load("<html lang=en>" + PageStyle + html);
        context.Document!.DocumentElement!.SetAttribute("lang", "en");

        var pdf = Reopen(context.PrintToPdf());

        Assert.Equal(expected, Format(Assert.Single(pdf.StructureTree.Elements).Children));

        static string Format(IEnumerable<PdfStructureElement> elements)
            => string.Join(' ', elements.Select(element => element.Type + (element.Language is { } language ? ":" + language : "") + (element.Children.Count > 0 ? "(" + Format(element.Children) + ")" : "")));
    }

    [Theory]
    [InlineData("<a href='https://example.org/' aria-label=Home style='display: block; width: 20px; height: 20px; background: url(/a.png)'></a>", "Home")]
    [InlineData("<a href='https://example.org/' aria-label=Home style='display: block; width: 20px; height: 20px; background: linear-gradient(red, blue)'></a>", "Home")]
    [InlineData("<a href='https://example.org/'><img src='/a.png' alt=Logo width=20 height=20></a>", "Logo")]
    [InlineData("<a href='https://example.org/' aria-label=Spoken>Text</a>", "Spoken")]
    [InlineData("<a href='https://example.org/'>Some <b>text</b></a>", "Some text")]
    [InlineData("<a href='https://example.org/'><img src='/a.png' width=20 height=20></a>", "https://example.org/")]
    public void PrintToPdf_DescriptionOfTheLinks(string html, string expected)
    {
        _pages.Resources["/a.png"] = (TestPages.CreatePng(1, 1, new Rgba32(255, 0, 0, 255)), "image/png");
        var context = _pages.Load(PageStyle + html);

        var pdf = Reopen(context.PrintToPdf());

        Assert.Equal(expected, Assert.Single(pdf.Pages[0].Annotations.OfType<PdfLinkAnnotation>()).Contents);
        Assert.Equal("Link", Assert.Single(Assert.Single(pdf.StructureTree.Elements).Children).Type);
    }

    [Theory]
    [InlineData("a::before { content: 'Before ' } a::after { content: ' after' }", "Before Text after")]
    [InlineData("b::after { content: '!' }", "Text!")]
    [InlineData("p::before { content: 'Other' }", "Text")]
    public void PrintToPdf_GeneratedContentIsInTheDescriptionOfTheLinks(string style, string expected)
    {
        var context = _pages.Load(PageStyle + "<style>" + style + "</style><p><a href='https://example.org/'><b>Text</b></a></p>");

        var pdf = Reopen(context.PrintToPdf());

        Assert.Equal(expected, Assert.Single(pdf.Pages[0].Annotations.OfType<PdfLinkAnnotation>()).Contents);
    }

    [Theory]
    [InlineData("<p><a href='https://example.com/' aria-label=Home><span aria-hidden=true>X</span></a></p>", "P(Link)", "Home")]
    [InlineData("<p><a href='https://example.com/' aria-label=Home><svg aria-hidden=true width=20 height=20><rect width=20 height=20 /></svg></a></p>", "P(Link)", "Home")]
    [InlineData("<p><a href='https://example.com/' aria-hidden=true>X</a>A</p>", "P(Link)", "X")]
    [InlineData("<div aria-hidden=true><p>X <a href='https://example.com/'>Y</a></p></div><p>A</p>", "Link P", "Y")]
    [InlineData("<table><tr><td aria-hidden=true><a href='https://example.com/'>X</a></td><td>A</td></tr></table>", "Table(TBody(TR(TD(Link) TD)))", "X")]
    [InlineData("<ul><li aria-hidden=true><a href='https://example.com/'>X</a></li><li>A</li></ul>", "L(LI(LBody(Link)) LI(LBody))", "X")]
    public void PrintToPdf_LinksOfHiddenContent(string html, string expected, string contents)
    {
        var context = _pages.Load(PageStyle + html);

        var pdf = Reopen(context.PrintToPdf());

        Assert.Equal(contents, Assert.Single(pdf.Pages[0].Annotations.OfType<PdfLinkAnnotation>()).Contents);
        Assert.Equal(expected, Format(Assert.Single(pdf.StructureTree.Elements).Children));
        Assert.DoesNotContain(PdfAccessibilityInspector.Inspect(pdf).Issues, issue => issue.Kind is PdfAccessibilityIssueKind.UntaggedAnnotation or PdfAccessibilityIssueKind.UntaggedContent);

        static string Format(IEnumerable<PdfStructureElement> elements)
            => string.Join(' ', elements.Select(element => element.Type + (element.Children.Count > 0 ? "(" + Format(element.Children) + ")" : "")));
    }

    [Theory]
    [InlineData("extra&shy;ordinary - word")]
    [InlineData("<span style='hyphens: auto'>extraordinary</span>")]
    public void PrintToPdf_HyphensOfTheLinesAreSoftHyphens(string html)
    {
        var context = _pages.Load(PageStyle + "<p lang=en style='width: 60px; font-family: sans-serif'>" + html + "</p>");

        var pdf = Reopen(context.PrintToPdf());

        // The two parts of the word are on two lines: the word is joined when the text is extracted
        Assert.Contains("extraordinary", pdf.Pages[0].ExtractText(), StringComparison.Ordinal);
    }

    [Fact]
    public void PrintToPdf_AlternateTextOfAFormula()
    {
        var context = _pages.Load(PageStyle + "<math alttext='x squared'><msup><mi>x</mi><mn>2</mn></msup></math>");

        var pdf = Reopen(context.PrintToPdf());

        Assert.Equal("x squared", Assert.Single(Assert.Single(pdf.StructureTree.Elements).Children).AlternateDescription);
    }

    [Theory]
    [InlineData("<iframe style='width: 200px; height: 60px' srcdoc='<p>Shown</p><div style=height:300px></div><p>Clipped</p>'></iframe>", true)]
    [InlineData("<div style='height: 40px; overflow: hidden'><p>Shown</p><div style='height: 300px'></div><p>Clipped</p></div>", true)]
    [InlineData("<p>Shown</p><p style='position: absolute; clip: rect(0, 0, 0, 0)'>Clipped</p>", false)]
    [InlineData("<p>Shown</p><p style='clip-path: inset(50%)'>Clipped</p>", false)]
    public void PrintToPdf_AFilterKeepsTheClipsOfTheTexts(string html, bool hasClippedText)
    {
        var text = Print("");
        var filtered = Print("filter: grayscale(1)");
        var transformed = Print("transform: perspective(2000px) rotateY(5deg)");

        Assert.Contains("Shown", text, StringComparison.Ordinal);
        Assert.Equal(hasClippedText, text.Contains("Clipped", StringComparison.Ordinal));
        Assert.Equal(text, filtered);
        Assert.Equal(hasClippedText, transformed.Contains("Clipped", StringComparison.Ordinal));

        string Print(string style)
        {
            var context = _pages.Load(PageStyle + "<div style='" + style + "'>" + html + "</div>");
            var page = Reopen(context.PrintToPdf()).Pages[0];

            // The invisible texts over the image of the scope have its clips
            if (hasClippedText && style.Length > 0)
            {
                var content = string.Join(' ', Encoding.Latin1.GetString(page.GetContentData()).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                var invisibleText = content.LastIndexOf(" 3 Tr ", StringComparison.Ordinal);
                Assert.NotEqual(-1, invisibleText);
                var scope = content[content.LastIndexOf("BDC q ", invisibleText, StringComparison.Ordinal)..invisibleText];
                Assert.Contains(" re W n ", scope, StringComparison.Ordinal);
            }

            return page.ExtractText();
        }
    }

    [Theory]
    [InlineData("<div style='filter: grayscale(1)'><h1>Title</h1><p>Text</p></div>", "H1 P")]
    [InlineData("<div style='mask-image: linear-gradient(black, transparent)'><h1>Title</h1><p>Text</p></div>", "H1 P")]
    [InlineData("<div style='transform: perspective(200px) rotateY(20deg)'><h1>Title</h1><p>Text</p></div>", "H1 P")]
    [InlineData("<div style='opacity: 0.5'><div style='filter: grayscale(1)'><h1>Title</h1><p>Text</p></div></div>", "H1 P")]
    [InlineData("<h1 style='background: linear-gradient(red, blue); background-clip: text; color: transparent'>Title</h1><p>Text</p>", "H1 P")]
    [InlineData("<h1 style='text-shadow: 1px 1px red, 2px 2px 2px blue; -webkit-text-stroke: 1px red'>Title</h1><p>Text</p>", "H1 P")]
    [InlineData("<h1 style='color: transparent; -webkit-text-stroke: 1px red'>Title</h1><p>Text</p>", "H1 P")]
    public void PrintToPdf_EachTextIsReadOnce(string html, string types)
    {
        var context = _pages.Load(PageStyle + html);

        var pdf = Reopen(context.PrintToPdf());

        // One marked-content sequence for each element: the images, the shadows and the strokes are artifacts
        var text = pdf.Pages[0].ExtractText();
        Assert.Contains("Title", text, StringComparison.Ordinal);
        Assert.Contains("Text", text, StringComparison.Ordinal);
        var elements = Descendants(pdf.StructureTree.Elements).Where(element => GetKids(element).Any(kid => GetMarkedContentIdentifier(kid) >= 0)).ToArray();
        Assert.Equal(types, string.Join(' ', elements.Select(element => element.Type)));
        Assert.All(elements, element => Assert.Single(GetKids(element)));
        Assert.DoesNotContain(PdfAccessibilityIssueKind.UntaggedContent, PdfAccessibilityInspector.Inspect(pdf).Issues.Select(issue => issue.Kind));
    }

    [Theory]
    [InlineData("<math><mo>(</mo><mfrac><mi>a</mi><mfrac><mi>b</mi><mi>c</mi></mfrac></mfrac><mo>)</mo></math>", "()")]
    [InlineData("<math><msqrt><mfrac><mi>a</mi><mfrac><mi>b</mi><mi>c</mi></mfrac></mfrac></msqrt></math>", "\u221A")]
    public void PrintToPdf_StretchedMathSymbolsHaveTheirText(string html, string symbols)
    {
        var context = _pages.Load(PageStyle + "<p>" + html + "</p>");

        var pdf = Reopen(context.PrintToPdf());

        var text = pdf.Pages[0].ExtractText();
        Assert.All(symbols, symbol => Assert.Single(text, c => c == symbol));
    }

    [Fact]
    public void PrintToPdf_LinksOfANestedDocument()
    {
        var context = _pages.Load(PageStyle + "<iframe title=Frame width=200 height=60 srcdoc='<a href=#end>A</a> <a href=https://example.org/>B</a><p id=end>C</p><p style=\"margin-top: 300px\"><a href=https://example.org/hidden>D</a></p>'></iframe>");

        var pdf = Reopen(context.PrintToPdf());

        // The last link is scrolled out of the frame
        Assert.Equal(2, pdf.Pages.Sum(page => page.Annotations.Count));
        Assert.Equal("Frame", Assert.Single(Assert.Single(pdf.StructureTree.Elements).Children).Title);
    }

    [Fact]
    public void PrintToPdf_FiresBeforePrintAndAfterPrint()
    {
        var context = _pages.Load(PageStyle + "<p id=a hidden>Shown</p><iframe srcdoc='<p>Frame</p>'></iframe>");
        var frameWindow = Assert.Single(context.Children).Window;
        var events = new List<string>();
        context.Window.AddEventListener("beforeprint", e =>
        {
            context.Document.GetElementById("a")!.RemoveAttribute("hidden");
            events.Add("top:" + e.Type);
        });
        context.Window.AddEventListener("afterprint", e => events.Add("top:" + e.Type));
        frameWindow.AddEventListener("beforeprint", e => events.Add("frame:" + e.Type));
        frameWindow.AddEventListener("afterprint", e => events.Add("frame:" + e.Type));

        var pdf = Reopen(context.PrintToPdf());

        Assert.Equal(["top:beforeprint", "frame:beforeprint", "top:afterprint", "frame:afterprint"], events);
        Assert.Contains("Shown", pdf.Pages[0].ExtractText(), StringComparison.Ordinal);
    }

    [Fact]
    public void PrintToPdf_ListenersOfThePrintEventsCannotPrintAgain()
    {
        var context = _pages.Load(PageStyle + "<p>Text</p>");
        var exceptions = new List<Exception>();
        context.Window.AddEventListener("beforeprint", _ => exceptions.Add(Assert.Throws<InvalidOperationException>(() => context.PrintToPdf())));
        context.Window.AddEventListener("afterprint", _ => exceptions.Add(Assert.Throws<InvalidOperationException>(() => context.PrintToPdf())));

        var pdf = Reopen(context.PrintToPdf());

        Assert.Equal(2, exceptions.Count);
        Assert.Single(pdf.Pages);

        // (the document can be printed again once the printing ends)
        Assert.Single(Reopen(context.PrintToPdf()).Pages);
        Assert.Equal(4, exceptions.Count);
    }

    [Fact]
    public void PrintToPdf_NestedDocumentSplitBetweenPagesIsReadOnce()
    {
        var context = _pages.Load(PageStyle + "<iframe width=200 height=500 srcdoc='<p>A</p><p style=\"margin-top: 350px\">B</p>'></iframe>");

        var pdf = Reopen(context.PrintToPdf());

        Assert.True(pdf.Pages.Count > 1);
        var paragraphs = Assert.Single(Assert.Single(pdf.StructureTree.Elements).Children).Children;
        Assert.Equal(["P", "P"], paragraphs.Select(element => element.Type));
        Assert.All(paragraphs, element => Assert.Single(GetKids(element)));
    }

    [Fact]
    public void PrintToPdf_LinksOfAnSvgImage()
    {
        var context = _pages.Load(PageStyle + "<svg width=90 height=20><a href='https://example.org/'><rect width=9 height=9 /></a><a xlink:href='https://example.org/'><text x=20 y=9>A</text></a></svg>");

        var pdf = Reopen(context.PrintToPdf());

        Assert.Equal(2, pdf.Pages[0].Annotations.Count);
        Assert.DoesNotContain(PdfAccessibilityIssueKind.UntaggedContent, PdfAccessibilityInspector.Inspect(pdf).Issues.Select(issue => issue.Kind));
    }

    [Theory]
    [InlineData("<table><tr><th>A</th><th>B</th><td>1</td></tr></table>", "Row Row")]
    [InlineData("<table><tr><td></td><th>A</th><th>B</th></tr></table>", "Column Column")]
    [InlineData("<table><tr><td>1</td><th>A</th></tr></table>", "Row")]
    [InlineData("<div role=table><div role=row><div role=columnheader>A</div><div role=rowheader>B</div></div></div>", "Column Row")]
    public void PrintToPdf_ScopeOfSeveralHeaderCells(string html, string expected)
    {
        var context = _pages.Load(PageStyle + html);

        var pdf = Reopen(context.PrintToPdf());

        Assert.Equal(expected, string.Join(' ', Descendants(pdf.StructureTree.Elements).Where(element => element.Type == "TH").Select(cell => Assert.IsType<PdfName>(cell.GetAttribute("Table", "Scope")).Value)));
    }

    private static PdfObject[] GetKids(PdfStructureElement element) => element.Dictionary[PdfName.Create("K")] switch
    {
        null => [],
        PdfArray kids => [.. kids],
        var kid => [kid],
    };

    /// <summary>Returns the identifier of the marked content a kid of a structure element is, or -1 when it is an element.</summary>
    private static int GetMarkedContentIdentifier(PdfObject kid) => kid switch
    {
        PdfInteger identifier => (int)identifier.Value,
        PdfDictionary dictionary => (int)Assert.IsType<PdfInteger>(dictionary[PdfName.Create("MCID")]).Value,
        _ => -1,
    };

    private static IEnumerable<PdfStructureElement> Descendants(IEnumerable<PdfStructureElement> elements) => elements.SelectMany(element => Descendants(element.Children).Prepend(element));

    [Theory]
    [InlineData("<table><thead><tr><th>Head</th></tr></thead><tfoot><tr><td>Foot</td></tr></tfoot><tbody><tr><td style='height: 80px'>A</td></tr><tr><td style='height: 80px'>B</td></tr></tbody></table>", "Head")]
    [InlineData("<table><thead><tr><th>Head</th></tr></thead><tfoot><tr><td>Foot</td></tr></tfoot><tbody><tr><td style='height: 80px'>A</td></tr><tr><td style='height: 80px'>B</td></tr></tbody></table>", "Foot")]
    [InlineData("<div style='position: fixed; bottom: 0'>Fixed</div><p>A</p><p style='break-before: page'>B</p>", "Fixed")]
    public void PrintToPdf_RepeatedContentIsReadOnce(string html, string repeated)
    {
        var context = _pages.Load(PageStyle + html);

        var pdf = Reopen(context.PrintToPdf());

        Assert.Equal(2, pdf.Pages.Count);
        Assert.All(pdf.Pages, page => Assert.Contains(repeated, page.ExtractText(), StringComparison.Ordinal));
        Assert.DoesNotContain(PdfAccessibilityIssueKind.UntaggedContent, PdfAccessibilityInspector.Inspect(pdf).Issues.Select(issue => issue.Kind));
    }

    [Fact]
    public void PrintToPdf_EmphasisMarksAreArtifactsWithText()
    {
        var context = _pages.Load(PageStyle + "<p>A <span style='text-emphasis: dot'>bc</span> d</p>");

        var pdf = Reopen(context.PrintToPdf());

        Assert.Equal(2, pdf.Pages[0].ExtractText().Count(c => c == '\u2022'));
        var paragraph = Assert.Single(Assert.Single(pdf.StructureTree.Elements).Children);
        Assert.Equal("P", paragraph.Type);
        Assert.DoesNotContain(PdfAccessibilityIssueKind.UntaggedContent, PdfAccessibilityInspector.Inspect(pdf).Issues.Select(issue => issue.Kind));
    }

    [Fact]
    public void PrintToPdf_HeadingRolesAreInTheOutline()
    {
        var context = _pages.Load(PageStyle + "<div role=heading aria-level=1>A</div><h2>B</h2><h2 role=none>C</h2><h2 aria-hidden=true>D</h2>");

        var pdf = Reopen(context.PrintToPdf());

        var heading = Assert.Single(pdf.Outlines);
        Assert.Equal("A", heading.Title);
        Assert.Equal(["B", "D"], heading.Children.Select(item => item.Title));
    }

    [Fact]
    public void PrintToPdf_TranslucentGroupIsContent()
    {
        // The group of the paragraph starts with its background (an artifact): the group is marked as its text
        var context = _pages.Load(PageStyle + "<p style='opacity: 0.5; background: yellow'>Faded</p>");

        var pdf = Reopen(context.PrintToPdf());
        var root = Assert.Single(pdf.StructureTree.Elements);

        Assert.Equal(["P"], root.Children.Select(element => element.Type));
        Assert.Equal("Faded", pdf.Pages[0].ExtractText());
    }

    [Fact]
    public void PrintToPdf_Metadata()
    {
        var context = _pages.Load("<html lang=fr><title>The title</title><meta name=author content='An author'><p>Text</p></html>");

        var pdf = Reopen(context.PrintToPdf());

        Assert.Equal("The title", pdf.Information.Title);
        Assert.Equal("An author", pdf.Information.Author);
        Assert.Equal("fr", pdf.Language);
    }

    [Fact]
    public void PrintToPdf_Options()
    {
        var context = _pages.Load("<h1>Heading</h1><a href='https://example.org/'>link</a>");

        var pdf = Reopen(context.PrintToPdf(options: new PdfPrintOptions { Tagged = false, IncludeLinks = false, IncludeOutlines = false, Title = "Custom" }));

        Assert.False(pdf.StructureTree.Exists);
        Assert.Empty(pdf.Pages[0].Annotations);
        Assert.Empty(pdf.Outlines);
        Assert.Equal("Custom", pdf.Information.Title);
        Assert.Throws<ArgumentException>(() => context.PrintToPdf(options: new PdfPrintOptions { RasterizationScale = 0 }));
    }

    [Fact]
    public void PrintToPdf_ToStream()
    {
        var context = _pages.Load(PageStyle + "<p>Text</p>");
        using var stream = new MemoryStream();

        context.PrintToPdf(stream);

        Assert.Equal("%PDF-"u8.ToArray(), stream.ToArray()[..5]);
        Assert.Single(PdfDocument.Open(stream.ToArray()).Pages);
    }

    [Fact]
    public void PrintToPdf_TheOutputIsDeterministic()
    {
        var context = _pages.Load(PageStyle + RenderingDocuments["gradients"] + RenderingDocuments["text"]);

        Assert.Equal(context.PrintToPdf().ToByteArray(), context.PrintToPdf().ToByteArray());
    }

    [Fact]
    public void PrintToPdf_LongDocument_HasEachElementOnce()
    {
        // More nodes than a block of the tables of the structure has buckets
        const int RowCount = 2500;
        var html = new System.Text.StringBuilder("<style>@page { size: 300px 2000px; margin: 0 } td { padding: 0 }</style><table>");
        for (var i = 0; i < RowCount; i++)
        {
            html.Append(System.Globalization.CultureInfo.InvariantCulture, $"<tr><td>a{i}<td><b>b{i}</b>");
        }

        var pdf = Reopen(_pages.Load(html.Append("</table>").ToString()).PrintToPdf());

        var cells = Descendants(pdf.StructureTree.Elements).Where(element => element.Type == "TD").ToArray();
        Assert.Equal(RowCount * 2, cells.Length);
        Assert.All(cells, cell => Assert.Single(GetKids(cell)));
        Assert.Equal(Enumerable.Range(0, RowCount).Select(i => $"a{i} b{i}"), pdf.Pages.SelectMany(page => page.ExtractText().Split('\n')));
    }

    [Fact]
    public void PrintToPdf_DocumentsConvertedInParallel_AreTheSame()
    {
        // The documents have different glyphs of the same fonts, and instances of a variable font
        string[] documents =
        [
            "<p style='font: 14px sans-serif'>Invoice 42</p><a href='https://example.com/'>Link</a>",
            "<p style='font: 14px sans-serif'>Quick <b>brown</b> fox</p>",
            "<p style='font: 600 14px sans-serif'>Jumps <i>over</i></p><table><tr><td>A<td>B</table>",
            "<p style='font: 14px serif'>\u00C9t\u00E9 \u0395\u03BB</p><h1>Title</h1>",
        ];
        var expected = documents.Select(Print).ToArray();
        var results = new byte[documents.Length * 8][];

        Parallel.For(0, results.Length, index => results[index] = Print(documents[index % documents.Length]));

        for (var i = 0; i < results.Length; i++)
        {
            Assert.True(expected[i % documents.Length].AsSpan().SequenceEqual(results[i]), $"The document {i} is not the same");
        }

        static byte[] Print(string html)
        {
            using var context = new BrowsingContext(new BrowsingContextOptions { RenderingBackend = new ImagingRenderingBackend() });
            context.Navigate("https://example.com/", _ => "<!DOCTYPE html>" + html);
            return context.PrintToPdf().ToByteArray();
        }
    }

    /// <summary>Serves the Noto Sans font, and returns the style that declares it as the <c>Noto</c> family.</summary>
    private string LoadFont()
    {
        _pages.Resources["/noto.ttf"] = (File.ReadAllBytes(RepositoryPaths.Fonts / "noto-sans/NotoSans-Regular.subset.ttf"), "font/ttf");
        return "<style>@font-face { font-family: Noto; src: url(/noto.ttf) }</style>";
    }

    private static PdfDocument Reopen(PdfDocument document) => PdfDocument.Open(document.ToByteArray());

    /// <summary>Renders the pages of the PDF document and compares them to the pages rasterized from the same document.</summary>
    /// <remarks>
    /// Set the <c>PDF_RENDERING_TEST_OUTPUT</c> environment variable to a directory to save the PDF documents and the images
    /// compared (<c>-expected.png</c>, <c>-actual.png</c>).
    /// </remarks>
    private static void AssertRendersAsTheRasterizer(BrowsingContext context, PdfDocument pdf, [System.Runtime.CompilerServices.CallerMemberName] string testName = "")
    {
        var output = Environment.GetEnvironmentVariable("PDF_RENDERING_TEST_OUTPUT");
        var name = testName + (context.Document.QuerySelector("[data-case]")?.GetAttribute("data-case") is { } caseName ? "-" + caseName : "");
        if (!string.IsNullOrEmpty(output))
        {
            Directory.CreateDirectory(output);
            File.WriteAllBytes(Path.Combine(output, name + ".pdf"), pdf.ToByteArray());
        }

        var expected = context.RenderPages();
        try
        {
            Assert.Equal(expected.Count, pdf.Pages.Count);
            for (var i = 0; i < expected.Count; i++)
            {
                using var actual = PdfRenderer.RenderPage(pdf.Pages[i], new PdfRenderOptions { Dpi = 96, UseSystemFonts = false });
                if (!string.IsNullOrEmpty(output))
                {
                    expected[i].Save(Path.Combine(output, $"{name}-{i + 1}-expected.png"));
                    actual.Save(Path.Combine(output, $"{name}-{i + 1}-actual.png"));
                }

                AssertSimilar(expected[i], actual, $"page {i + 1}");
            }
        }
        finally
        {
            foreach (var page in expected)
            {
                page.Dispose();
            }
        }
    }

    /// <summary>
    /// Asserts that two images are the same but for the antialiasing of the edges: at most 2% of the pixels differ by more
    /// than 48 in a channel, and the mean difference is small.
    /// </summary>
    private static void AssertSimilar(Image<Rgba32> expected, Image<Rgba32> actual, string name)
    {
        Assert.Equal((expected.Width, expected.Height), (actual.Width, actual.Height));
        var different = 0;
        var total = 0L;
        var expectedFrame = expected.Frames[0];
        var actualFrame = actual.Frames[0];
        for (var y = 0; y < expected.Height; y++)
        {
            for (var x = 0; x < expected.Width; x++)
            {
                var a = expectedFrame[x, y];
                var b = actualFrame[x, y];
                var difference = Math.Max(Math.Max(Math.Abs(a.R - b.R), Math.Abs(a.G - b.G)), Math.Abs(a.B - b.B));
                total += difference;
                if (difference > 48)
                {
                    different++;
                }
            }
        }

        var count = expected.Width * expected.Height;
        var mean = (double)total / count;
        Assert.True(different <= count * 0.02 && mean < 4, $"{name}: {different} of {count} pixels differ, mean difference {mean:F2}");
    }

    [Fact]
    public void Documentation_PrintOptions()
    {
        #region WebPlatformPdf_PrintOptions
        using var context = new BrowsingContext(new BrowsingContextOptions { RenderingBackend = new ImagingRenderingBackend() });
        context.Navigate("https://example.com/invoices/42", _ => """
            <!DOCTYPE html>
            <title>Invoice 42</title>
            <h1>Invoice 42</h1>
            <p>Thank you for your order.</p>
            """);
        context.EventLoop.RunUntilIdle();

        using var stream = new MemoryStream(); // or a FileStream
        context.PrintToPdf(stream, new PrintOptions
        {
            PageWidth = 794,    // A4 at 96 dpi, in CSS px, for the pages without @page size
            PageHeight = 1123,
            MarginTop = 48,
            MarginBottom = 48,
            DisplayHeaderFooter = true,
            FooterTemplate = """<div style="width: 100%; font-size: 10px; text-align: center"><span class="pageNumber"></span> / <span class="totalPages"></span></div>""",
        });
        #endregion

        var document = PdfDocument.Open(stream.ToArray());
        Assert.Single(document.Pages);
        Assert.Equal("Invoice 42", document.Information.Title);
    }

    // The first browsing context that renders its documents creates the shared data (the rules of the user agent style sheet, the
    // default font...) on other threads. The libraries are loaded again in another context, where nothing is created yet
    [Fact]
    public void FirstDocuments_RenderedByManyThreads()
    {
        var expected = FirstDocuments.Render();
        for (var i = 0; i < 3; i++)
        {
            var loadContext = new LibraryLoadContext();
            var type = loadContext.LoadFromAssemblyName(typeof(FirstDocuments).Assembly.GetName()).GetType(typeof(FirstDocuments).FullName!, throwOnError: true)!;
            Assert.NotSame(typeof(FirstDocuments), type);
            var actual = type.GetMethod(nameof(FirstDocuments.Render))!.CreateDelegate<Func<byte[][]>>()();
            Assert.Equal(expected.Length, actual.Length);
            for (var j = 0; j < expected.Length; j++)
            {
                Assert.True(expected[j].AsSpan().SequenceEqual(actual[j]), $"The document {j} is not the same");
            }
        }
    }

    /// <summary>Loads the assemblies of the repository again, with their own static fields.</summary>
    private sealed class LibraryLoadContext() : AssemblyLoadContext("First documents")
    {
        protected override Assembly? Load(AssemblyName assemblyName)
        {
            if (assemblyName.Name?.StartsWith("Meziantou.", StringComparison.Ordinal) is not true)
                return null;

            var path = Path.Combine(AppContext.BaseDirectory, assemblyName.Name + ".dll");
            return File.Exists(path) ? LoadFromAssemblyPath(path) : null;
        }
    }

    /// <summary>Renders documents on several threads that start at the same time.</summary>
    public static class FirstDocuments
    {
        private static readonly string[] Documents =
        [
            "<!DOCTYPE html><h1>Hello</h1><p>A short paragraph.</p>",
            "<!DOCTYPE html><style>p { font-family: sans-serif; color: rgb(10 20 30 / 50%); text-shadow: 1px 1px red }</style><p>Text (\u0395\u03BB\u03BB\u03B7\u03BD\u03B9\u03BA\u03AC)</p>",
            "<table border=1><tr><td>Quirks<td>mode</table>",
        ];

        public static byte[][] Render()
        {
            var results = new byte[Documents.Length * 2][];
            using var barrier = new Barrier(results.Length);
            var tasks = Enumerable.Range(0, results.Length).Select(index => Task.Factory.StartNew(() =>
            {
                barrier.SignalAndWait();
                results[index] = Render(Documents[index / 2], print: index % 2 == 0);
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
            Task.WaitAll(tasks);
            return results;
        }

        private static byte[] Render(string html, bool print)
        {
            using var context = new BrowsingContext(new BrowsingContextOptions
            {
                Viewport = new ViewportOptions { Width = 300, Height = 200 },
                RenderingBackend = new ImagingRenderingBackend(),
            });
            context.Navigate("https://example.com/", _ => html);
            context.EventLoop.RunUntilIdle();
            return print ? context.PrintToPdf(options: new PdfPrintOptions()).ToByteArray() : context.TakeScreenshotAsPng();
        }
    }
}
