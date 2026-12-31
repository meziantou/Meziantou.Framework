using System.Diagnostics;
using System.Runtime;
using System.Globalization;
using System.Text;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Imaging;
using Meziantou.Framework.WebPlatform.PdfRendering;

namespace Meziantou.Framework.WebPlatform.FirstPage.Benchmarks;

/// <summary>Renders a page as an application that renders a single page does.</summary>
internal static class FirstPage
{
    public static IReadOnlyList<string> Outputs { get; } = ["pdf", "png"];

    /// <summary>
    /// The pages: a short text in a font that the page embeds, the same text in the default font, a text in several scripts, and
    /// an article with a table.
    /// </summary>
    public static IReadOnlyList<string> PageNames { get; } = ["tiny", "default-font", "international", "article"];

    /// <summary>Renders a page twice in this process, and writes what it measured to the standard output.</summary>
    public static int Render(string output, string page)
    {
        var html = CreatePage(page);

        var allocated = GC.GetTotalAllocatedBytes(precise: true);
        var jitTime = JitInfo.GetCompilationTime();
        var methods = JitInfo.GetCompiledMethodCount();
        var start = Stopwatch.GetTimestamp();
        var firstPage = RenderPage(output, html);
        var firstPageTime = Stopwatch.GetElapsedTime(start);
        jitTime = JitInfo.GetCompilationTime() - jitTime;
        methods = JitInfo.GetCompiledMethodCount() - methods;
        allocated = GC.GetTotalAllocatedBytes(precise: true) - allocated;

        start = Stopwatch.GetTimestamp();
        var secondPage = RenderPage(output, html);
        var secondPageTime = Stopwatch.GetElapsedTime(start);
        if (!firstPage.AsSpan().SequenceEqual(secondPage))
            throw new InvalidOperationException("The first page and the second one are not the same");

        Console.Write(new FirstPageResult(firstPageTime.TotalMilliseconds, jitTime.TotalMilliseconds, methods, allocated, secondPageTime.TotalMilliseconds).Format());
        return 0;
    }

    private static byte[] RenderPage(string output, string html)
    {
        var backend = new ImagingRenderingBackend(new ImagingRenderingBackendOptions { MaxDegreeOfParallelism = Environment.ProcessorCount });
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            Viewport = new ViewportOptions { Width = 1280, Height = 720 },
            RenderingBackend = backend,
        });
        context.Navigate("https://example.com/", _ => html);
        context.EventLoop.RunUntilIdle();
        return output switch
        {
            "pdf" => context.PrintToPdf(options: new PdfPrintOptions()).ToByteArray(),
            "png" => context.TakeScreenshotAsPng(),
            _ => throw new ArgumentException("Unknown output: " + output, nameof(output)),
        };
    }

    private static string CreatePage(string name) => name switch
    {
        "tiny" => "<!DOCTYPE html><title>Letter</title>" + CreateFontStyle() + "<h1>Hello</h1><p>A short paragraph.</p>",
        "default-font" => "<!DOCTYPE html><title>Letter</title><h1>Hello</h1><p>A short paragraph.</p>",
        "international" => "<!DOCTYPE html><title>Letter</title>" + CreateFontStyle() + "<h1>Déjà vu, Übergröße</h1><p>Ελληνικά: η γρήγορη αλεπού.</p><p>Русский: быстрая лиса.</p>",
        "article" => CreateArticle(),
        _ => throw new ArgumentException("Unknown page: " + name, nameof(name)),
    };

    private static string CreateArticle()
    {
        var html = new StringBuilder("<!DOCTYPE html><title>Article</title>").Append(CreateFontStyle());
        html.Append("<style>body { font-size: 14px; line-height: 1.5 } table { border-collapse: collapse; width: 100% } td { border: 1px solid #ddd; padding: 2px 4px } .card { border-radius: 8px; background: linear-gradient(#eef, #fff); padding: 1em }</style>");
        for (var i = 1; i <= 20; i++)
        {
            html.Append(CultureInfo.InvariantCulture, $"<h2>Section {i}</h2>");
            html.Append("<p>").Insert(html.Length, "The quick brown fox jumps over the lazy dog, and <b>runs</b> to the <a href='#'>river</a>. ", 6).Append("</p>");
            html.Append(CultureInfo.InvariantCulture, $"<ul><li>First item<li>Second item</ul><div class='card'>Card {i}</div>");
            html.Append(CultureInfo.InvariantCulture, $"<table><tr><td>{i}<td>Product {i}<td>{i * 7 % 100} units</table>");
        }

        return html.ToString();
    }

    private static string CreateFontStyle()
    {
        using var stream = typeof(FirstPage).Assembly.GetManifestResourceStream("font.ttf")!;
        var font = new byte[stream.Length];
        stream.ReadExactly(font);
        return "<style>@font-face { font-family: Embedded; src: url(data:font/ttf;base64," + Convert.ToBase64String(font) + ") } body { font-family: Embedded }</style>";
    }
}
