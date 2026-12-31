using Meziantou.Framework.Imaging;
using Meziantou.Framework.Pdf;
using Meziantou.Framework.Pdf.TestHarness;
using Meziantou.Framework.Pdf.TestHarness.ExternalTools;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Imaging.Tests;

namespace Meziantou.Framework.WebPlatform.PdfRendering.Tests;

/// <summary>
/// External oracles of the printed PDF documents: qpdf checks the files, Poppler extracts their text, and veraPDF validates
/// the PDF/UA-1 and PDF/A-2a documents (the tools are downloaded by the Pdf test harness).
/// </summary>
public sealed class PdfPrintInteropTests : IDisposable
{
    private static readonly string EmojiFont = RepositoryPaths.Root / "tests" / "Meziantou.Framework.WebPlatform.Imaging.Tests" / "TestData" / "NotoColorEmoji-subset.ttf";

    private readonly TestPages _pages = new();

    public void Dispose() => _pages.Dispose();

    [Theory]
    [InlineData("ua1")]
    [InlineData("2a")]
    public async Task AccessibleDocumentConformsToItsLevel(string flavour)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var verapdf = await VeraPdfTool.LocateAsync(cancellationToken);
        var path = await WriteAsync("accessible-" + flavour, new PdfPrintOptions { PdfUAConformance = PdfUAConformance.PdfUA1, PdfAConformance = PdfAConformance.PdfA2A }, cancellationToken);

        var failures = await verapdf.ValidateAsync(path, flavour, cancellationToken);

        Assert.True(failures.Count == 0, $"veraPDF {VeraPdfTool.Version} {flavour}:\n" + string.Join('\n', failures));
    }

    [Fact]
    public async Task DocumentPassesTheCheckOfQpdf()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var qpdf = await QpdfTool.LocateAsync(cancellationToken);
        var path = await WriteAsync("qpdf", PdfPrintOptions.Default, cancellationToken);

        var result = await qpdf.CheckAsync(path, cancellationToken);

        Assert.True(result.ExitCode == 0, result.StandardOutputText + result.StandardError);
        Assert.Contains("No syntax or stream encoding errors found", result.StandardOutputText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TextIsExtractedByPoppler()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var poppler = await PopplerTool.LocateAsync(cancellationToken);
        var path = await WriteAsync("poppler", PdfPrintOptions.Default, cancellationToken);

        var text = await poppler.ExtractTextAsync(path, cancellationToken);

        Assert.Contains("An accessible document", text, StringComparison.Ordinal);
        Assert.Contains("office hours", text, StringComparison.Ordinal);

        // An instance of a variable font, and the emoji, once
        Assert.Contains("Regular sans", text, StringComparison.Ordinal);
        Assert.Contains("Bold sans", text, StringComparison.Ordinal);
        Assert.Contains("Italic sans", text, StringComparison.Ordinal);
        Assert.Equal(2, text.Split(PdfPrintTests.GetText(EmojiFont, 1)).Length);
        Assert.Equal(2, text.Split("日").Length);
    }

    /// <summary>The texts whose glyphs are not drawn with a font of the document are read by other readers too.</summary>
    [Theory]
    [InlineData("emoji", "<p style='font-family: ColorEmoji'>{0}</p>")]
    [InlineData("missing", "<p>Missing \u65E5</p>", "Missing \u65E5")]
    [InlineData("transparent", "<p style='color: transparent'>office hours</p>", "office hours")]
    [InlineData("filter", "<p style='filter: blur(1px)'>office hours</p>", "office hours")]
    public async Task InvisibleTextIsExtractedByAnotherReader(string name, string html, string? expected = null)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var pdfium = await PdfiumTool.LocateAsync(cancellationToken);
        _pages.Resources["/emoji.ttf"] = (File.ReadAllBytes(EmojiFont), "font/ttf");
        expected ??= PdfPrintTests.GetText(EmojiFont, 2);
        var context = LoadWithFont("<style>@font-face { font-family: ColorEmoji; src: url(/emoji.ttf) }</style>" + html.Replace("{0}", expected, StringComparison.Ordinal));
        var path = await WriteAsync("pdfium-" + name, context, PdfPrintOptions.Default, cancellationToken);

        Assert.Equal(expected, await pdfium.ExtractTextAsync(path, 0, cancellationToken));
    }

    /// <summary>The emoji shown with a font are on the line of their text in other readers.</summary>
    [Theory]
    [InlineData("inline", "<p>Office \U0001F308 hours</p>", "Office \U0001F308 hours")]
    [InlineData("heading", "<h1>Office \U0001F600 hours</h1>", "Office \U0001F600 hours")]
    [InlineData("sequences", "<p style='font-size: 40px'>\U0001F44D\U0001F3FD \U0001F468\u200D\U0001F469\u200D\U0001F467 \U0001F469\u200D\U0001F680</p>", "\U0001F44D\U0001F3FD \U0001F468\u200D\U0001F469\u200D\U0001F467 \U0001F469\u200D\U0001F680")]
    public async Task EmojiAreExtractedOnTheLineOfTheirText(string name, string html, string expected)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var pdfium = await PdfiumTool.LocateAsync(cancellationToken);
        var poppler = await PopplerTool.LocateAsync(cancellationToken);
        _pages.Resources["/emoji.ttf"] = (File.ReadAllBytes(RepositoryPaths.Fonts / "noto-color-emoji/Noto-COLRv1.subset.ttf"), "font/ttf");
        var context = LoadWithFont("<style>@font-face { font-family: ColorEmoji; src: url(/emoji.ttf) } p, h1 { font-family: Noto, ColorEmoji }</style>" + html);
        var path = await WriteAsync("emoji-" + name, context, PdfPrintOptions.Default, cancellationToken);

        Assert.Equal(expected, await pdfium.ExtractTextAsync(path, 0, cancellationToken));
        Assert.Equal(expected, (await poppler.ExtractTextAsync(path, cancellationToken)).Trim());
    }

    [Theory]
    [InlineData("link", "<p>Before <a href='https://example.org/'>link</a> after</p>", "Before|link|after")]
    [InlineData("inline", "<p>Before <code>code</code> middle <q>quote</q> after</p>", "Before|code|middle|\u201Cquote\u201D|after")]
    [InlineData("list", "<ol><li>Parent<ul><li>Child</li></ul>Tail</li><li>Next</li></ol>", "1. Parent|Child|Tail|2. Next")]
    [InlineData("blocks", "Start<div>Intro<p>Paragraph</p>Outro</div>End", "Start|Intro|Paragraph|Outro|End")]
    [InlineData("cell", "<table><tr><td>One <a href='https://example.org/'>two</a> three</td><td>Four</td></tr></table>", "One|two|three|Four")]
    [InlineData("positioned", "<p>Before <span style='position: relative'>positioned</span> after</p>", "Before|positioned|after")]
    [InlineData("positioned-link", "<p>Before <a href='https://example.org/' style='position: relative'>link</a> after</p>", "Before|link|after")]
    [InlineData("float", "<p>Before <span style='float: right'>floated</span> after</p>", "Before|floated|after")]
    [InlineData("generated", "<style>p::before { content: '[' } p::after { content: ']' }</style><p>Before <span style='position: relative'>positioned</span> <code>code</code></p>", "[Before|positioned|code|]")]
    [InlineData("opacity", "<div style='opacity: 0.5'><h1>Title</h1><p>Before <a href='https://example.org/'>link</a> after</p></div><p>End</p>", "Title|Before|link|after|End")]
    [InlineData("opacity-nested", "<div style='opacity: 0.5'>Intro<p style='opacity: 0.5'>Deep <code>code</code> text</p>Outro</div><p>End</p>", "Intro|Deep|code|text|Outro|End")]
    [InlineData("opacity-inline", "<p>Before <span style='opacity: 0.5'>faded <code>code</code> more</span> after</p>", "Before|faded|code|more|after")]
    [InlineData("shadow", "<div><template shadowrootmode=open><p>Start</p><slot></slot><p>End</p></template><p>Light <b>bold</b></p></div><p>After</p>", "Start|Light bold|End|After")]
    [InlineData("slots", "<div><template shadowrootmode=open><slot name=b></slot><slot name=a></slot><slot name=c><p>Fallback</p></slot></template><p slot=a>A</p><p slot=b>B</p></div>", "B|A|Fallback")]
    [InlineData("ellipsis", "<p style='width: 60px; overflow: hidden; white-space: nowrap; text-overflow: ellipsis'>Some <code>truncated text</code></p><p>End</p>", "Some|truncated text|\u2026|End")]
    [InlineData("ellipsis-lines", "<pre style='font: 12px Noto; width: 60px; overflow: hidden; text-overflow: ellipsis'>One long line here\nTwo long line here</pre>", "One long line here|\u2026|Two long line here|\u2026")]
    [InlineData("repeated", "<table><thead><tr><th>Head</th></tr></thead><tfoot><tr><td>Foot</td></tr></tfoot><tbody><tr><td style='height: 600px'>A</td></tr><tr><td style='height: 600px'>B</td></tr></tbody></table>", "Head|Foot|A|B")]
    [InlineData("fixed", "<div style='position: fixed; top: 0'>Fixed</div><p>A</p><p style='break-before: page'>B</p>", "Fixed|A|B")]
    [InlineData("ruby", "<p>A <ruby>b<rt>1</rt>c<rt>2</rt></ruby> d</p>", "A|b|1|c|2|d")]
    [InlineData("pages", "<p>Before <a href='https://example.org/'>link</a> after<br style='break-after: page'></p><div style='break-before: page'>Second <code>code</code> page</div>", "Before|link|after|Second|code|page")]
    [InlineData("filter", "<div style='filter: grayscale(1)'><h1>Title</h1><p>Before (one) <a href='https://example.org/'>link</a> after</p></div><p>End</p>", "Title|Before (one)|link|after|End")]
    [InlineData("gradient", "<h1 style='background: linear-gradient(red, blue); background-clip: text; color: transparent'>Title</h1><p>End</p>", "Title|End")]
    [InlineData("shadow-text", "<p style='text-shadow: 1px 1px red; -webkit-text-stroke: 1px red'>Text</p><p>End</p>", "Text|End")]
    [InlineData("iframe", "<p>Before</p><iframe srcdoc='<h1>Title</h1><p>Text <code>code</code></p>'></iframe><p>After</p>", "Before|Title|Text|code|After")]
    [InlineData("svg-text", "<svg width=200 height=30 aria-label=A><text y=20>One <a href='https://example.org/'>two</a> three</text></svg><p>End</p>", "One|two|three|End")]
    public async Task StructureIsReadInTheOrderOfTheDocument(string name, string html, string expected)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var poppler = await PopplerTool.LocateAsync(cancellationToken);
        var path = await WriteAsync("order-" + name, LoadWithFont(html), PdfPrintOptions.Default, cancellationToken);

        var texts = await poppler.ExtractStructureTextAsync(path, cancellationToken);

        Assert.Equal(expected.Split('|'), texts);
    }

    [Fact]
    public async Task StructureOfColumnsAndOfATableIsReadInTheVisualOrder()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var poppler = await PopplerTool.LocateAsync(cancellationToken);
        var path = await WriteAsync("order-columns", LoadWithFont("""
            <h1>Title</h1>
            <div style='columns: 2; column-fill: auto; height: 150px'>
              <p>Left one with a <a href='https://example.org/'>left link</a> inside</p>
              <p>Left two</p>
              <table style='break-before: column'><thead><tr><th>Name</th><th>Value</th></tr></thead><tbody><tr><td>A <code>code</code> cell</td><td>1</td></tr></tbody></table>
              <p>Right two</p>
            </div>
            <p>After</p>
            """), PdfPrintOptions.Default, cancellationToken);

        var texts = await poppler.ExtractStructureTextAsync(path, cancellationToken);

        Assert.Equal(["Title", "Left one with a", "left link", "inside", "Left two", "Name", "Value", "A", "code", "cell", "1", "Right two", "After"], texts);

        // The table is at the top of the second column: the structure reads the first column down to its end before it
        var lines = PdfDocument.Open(await File.ReadAllBytesAsync(path, cancellationToken)).Pages[0].ExtractTextLayout().Lines;
        var leftTwo = lines.Single(line => line.Text == "Left two").Bounds;
        var header = lines.Single(line => line.Text.StartsWith("Name", StringComparison.Ordinal)).Bounds;
        Assert.True(header.Left > leftTwo.Right && header.Bottom > leftTwo.Top, $"{leftTwo} {header}");
    }

    /// <summary>Loads a document that uses an embedded font.</summary>
    private BrowsingContext LoadWithFont(string html)
    {
        _pages.Resources["/noto.ttf"] = (File.ReadAllBytes(RepositoryPaths.Fonts / "noto-sans/NotoSans-Regular.subset.ttf"), "font/ttf");
        return _pages.Load("<style>@font-face { font-family: Noto; src: url(/noto.ttf) } @page { size: 400px 300px; margin: 10px } body { font: 12px Noto }</style>" + html);
    }

    /// <summary>Prints a document with headings, a paragraph with a link, a list, a table and an image, and writes the PDF file.</summary>
    private async Task<string> WriteAsync(string name, PdfPrintOptions options, CancellationToken cancellationToken)
    {
        _pages.Resources["/noto.ttf"] = (File.ReadAllBytes(RepositoryPaths.Fonts / "noto-sans/NotoSans-Regular.subset.ttf"), "font/ttf");
        _pages.Resources["/emoji.ttf"] = (File.ReadAllBytes(EmojiFont), "font/ttf");
        _pages.Resources["/a.png"] = (TestPages.CreatePng(2, 1, new Rgba32(255, 0, 0, 255), new Rgba32(0, 0, 255, 128)), "image/png");
        var context = _pages.Load($$"""
            <html lang=en>
            <title>An accessible document</title>
            <style>
              @font-face { font-family: Noto; src: url(/noto.ttf) }
              @font-face { font-family: ColorEmoji; src: url(/emoji.ttf) }
              @page { size: 400px 500px; margin: 20px }
              body { font: 12px Noto }
              th, td { border: 1px solid black }
            </style>
            <h1>An accessible document</h1>
            <p>Some text with a <a href='https://example.org/'>link</a>, and the office hours.</p>
            <p style='font-family: sans-serif'>Regular sans <b>Bold sans</b> <i>Italic sans</i></p>
            <p style='font-family: ColorEmoji'>{{PdfPrintTests.GetText(EmojiFont, 1)}}</p>
            <p style='font-family: sans-serif'>Missing 日</p>
            <ul><li>First item</li><li>Second item</li></ul>
            <table><thead><tr><th>Name</th><th>Value</th></tr></thead><tbody><tr><td>A</td><td>1</td></tr></tbody></table>
            <img src='/a.png' alt='Two dots' width=40 height=20>
            <h2 style='box-shadow: 2px 2px 4px gray'>A section</h2>
            <p style='opacity: 0.6'>Translucent text</p>
            </html>
            """);

        return await WriteAsync(name, context, options, cancellationToken);
    }

    private static async Task<string> WriteAsync(string name, BrowsingContext context, PdfPrintOptions options, CancellationToken cancellationToken)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "InteropOutput", "print-" + name + ".pdf");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, context.PrintToPdf(options: options).ToByteArray(), cancellationToken);
        return path;
    }
}
