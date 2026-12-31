using System.Globalization;
using System.Text;
using BenchmarkDotNet.Attributes;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Imaging;
using Meziantou.Framework.WebPlatform.PdfRendering;

namespace Meziantou.Framework.WebPlatform.Benchmarks;

/// <summary>
/// Converts an HTML document to a PDF file as an application that prints a document does: a new browsing context, the parsing,
/// the layout of the pages and the writing of the file are measured.
/// </summary>
[MemoryDiagnoser]
public class PrintToPdfBenchmarks
{
    private readonly ImagingRenderingBackend _backend = new();
    private string _html = "";

    /// <summary>
    /// An empty page and a short one (the fixed cost), a blurred shadow, the gradients and shadows of a card, a long article
    /// (the glyphs) and a long table.
    /// </summary>
    [Params("Empty", "Short", "Shadow", "Effects", "Article", "Table")]
    public string Page { get; set; } = "";

    [GlobalSetup]
    public void Setup() => _html = "<!DOCTYPE html>" + Page switch
    {
        "Empty" => "",
        "Short" => "<title>Letter</title><h1>Hello</h1><p>A short paragraph.</p>",
        "Shadow" => "<div style='width: 300px; height: 150px; margin: 40px; background: white; box-shadow: 0 8px 24px rgb(0 0 0 / 0.4)'></div>",
        "Effects" => """
            <style>div { width: 300px; height: 120px; margin: 30px; border-radius: 16px }</style>
            <div style="background: linear-gradient(135deg, #1e3a8a, #9333ea); box-shadow: 0 8px 24px rgb(0 0 0 / 0.4)"></div>
            <div style="background: radial-gradient(gold, crimson); box-shadow: inset 0 0 20px navy"></div>
            <div style="background: teal; opacity: 0.6; transform: rotate(3deg)"></div>
            """,
        "Article" => CreateArticle(sections: 40),
        "Table" => CreateTable(rows: 500),
        _ => throw new InvalidOperationException("Unknown page: " + Page),
    };

    [Benchmark]
    public int PrintToPdf()
    {
        using var context = new BrowsingContext(new BrowsingContextOptions { RenderingBackend = _backend });
        context.Navigate("https://example.com/", _ => _html);
        return context.PrintToPdf(options: new PdfPrintOptions()).ToByteArray().Length;
    }

    private static string CreateArticle(int sections)
    {
        var html = new StringBuilder("<title>Article</title><style>body { font: 14px/1.5 sans-serif }</style>");
        for (var i = 1; i <= sections; i++)
        {
            html.Append(CultureInfo.InvariantCulture, $"<h2>Section {i}</h2>");
            for (var paragraph = 0; paragraph < 3; paragraph++)
            {
                html.Append("<p>").Insert(html.Length, "The quick brown fox jumps over the lazy dog, and <b>runs</b> to the <a href='#'>river</a>. ", 6).Append("</p>");
            }
        }

        return html.ToString();
    }

    private static string CreateTable(int rows)
    {
        var html = new StringBuilder("<title>Table</title><style>table { border-collapse: collapse; width: 100% } td { border: 1px solid #ddd; padding: 2px 4px }</style><table>");
        for (var i = 1; i <= rows; i++)
        {
            html.Append(CultureInfo.InvariantCulture, $"<tr><td>{i}<td>Product {i}<td>{i * 7 % 100} units<td>{i * 13 % 1000}.50</tr>");
        }

        return html.Append("</table>").ToString();
    }
}
