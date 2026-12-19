using System.Globalization;
using System.Text;

namespace ChromiumDiff;

/// <summary>
/// Generates documents to print, from the parts that the print stylesheets of the applications combine: page rules (sizes,
/// margins, a first page without margins for a full-bleed cover, left and right pages of other widths), the styles of the
/// root of the application stylesheets (<c>html, body { height: 100% }</c>, <c>min-height: 100vh</c>, a flex body, a
/// reset), and content (paragraphs, headings that start a page or are kept with the next paragraph, paragraphs with orphans
/// and widows, lists, ordered lists, preformatted text, tables with a repeated header, grids, quotes whose decorations are
/// cloned on each page, boxes that avoid breaks, columns balanced or filled one after the other, flex rows, a cover page),
/// with scripts that change the document when it is printed (<c>beforeprint</c>). The same seed gives the same documents.
/// </summary>
internal static class PrintDocumentGenerator
{
    // (the words are at most 9 letters long, the text at most 12px, and the tables at most 3 columns: with the Ahem font of the
    // comparison, the content is not wider than the narrowest page area, an A5 page with margins of 1in; Chromium shrinks
    // the content wider than the page, see PrintComparison)
    private static readonly string[] Words =
    [
        "a", "an", "in", "of", "to", "and", "the", "page", "print", "sheet", "margin", "column", "layout", "content", "report",
        "invoice", "summary", "quarterly", "fragment", "document", "browser", "rendering", "paragraph", "heading",
        "table", "row", "cell", "header", "footer", "total", "amount", "customer", "address", "delivery",
        "quantity", "overview", "details", "results", "analysis",
        "figure", "chart", "diagram", "appendix", "reference", "chapter", "section", "note", "warning", "example", "value",
    ];

    private static readonly string[] PageSizes = ["", "size: A4;", "size: letter;", "size: A5;", "size: A4 landscape;", "size: 148mm 210mm;"];

    private static readonly string[] PageMargins = ["margin: 0;", "margin: 10mm;", "margin: 20mm 15mm;", "margin: 1in;", "margin: 15mm 20mm 25mm;"];

    private static readonly string[] FirstPageRules = ["", "@page :first { margin: 0 }", "@page :first { margin-top: 40mm }", "@page :first { size: A5 }"];

    private static readonly string[] SidePageRules = ["", "@page :left { margin-left: 25mm; margin-right: 10mm } @page :right { margin-left: 10mm; margin-right: 25mm }"];

    private static readonly string[] RootStyles =
    [
        "",
        "html, body { height: 100% }",
        "html { height: 100% }",
        "body { min-height: 100vh }",
        "body { display: flex; flex-direction: column; min-height: 100vh }",
        "*, ::before, ::after { box-sizing: border-box; margin: 0 } html { line-height: 1.5 }",
        "body { margin: 0; padding: 24px }",
    ];

    public static IEnumerable<(string Name, string Html)> Generate(int count, int seed)
    {
        var random = new Random(seed);
        for (var i = 0; i < count; i++)
        {
            yield return (string.Create(CultureInfo.InvariantCulture, $"generated-{seed}-{i}.html"), Generate(random));
        }
    }

    private static string Generate(Random random)
    {
        var html = new StringBuilder("<!DOCTYPE html><html><head><meta charset=utf-8><style>\n");
        html.Append("@page { ").Append(Pick(random, PageSizes)).Append(' ').Append(Pick(random, PageMargins)).Append(" }\n");
        html.Append(Pick(random, FirstPageRules)).Append('\n');
        html.Append(Pick(random, SidePageRules)).Append('\n');
        html.Append(CultureInfo.InvariantCulture, $"body {{ font-size: {random.Next(8, 13)}px }}\n");
        // (the widths of the columns of an automatic table layout depend on the content as on the screen: the comparison of the
        // layout compares them, see LayoutComparison)
        html.Append("table { width: 100%; border-collapse: collapse; table-layout: fixed } th, td { border: 1px solid #888; padding: 2px 4px; text-align: left }\n");
        html.Append(Pick(random, RootStyles)).Append('\n');
        html.Append("</style></head><body>\n");

        var scripts = new StringBuilder();
        if (random.Next(4) == 0)
        {
            html.Append("<section style='height: 100vh; break-after: page; display: flex; align-items: center; justify-content: center; background: #234; color: white'><h1>")
                .Append(Text(random, 2, 6)).Append("</h1></section>\n");
        }

        var blockCount = random.Next(3, 13);
        for (var i = 0; i < blockCount; i++)
        {
            switch (random.Next(15))
            {
                case 0:
                case 1:
                    html.Append("<p>").Append(Text(random, 8, 120)).Append("</p>\n");
                    break;

                case 2:
                    html.Append(random.Next(5) == 0 ? "<h2 style='break-before: page'>" : "<h2>").Append(Text(random, 2, 6)).Append("</h2>\n");
                    break;

                case 3:
                    html.Append("<ul>");
                    for (var j = random.Next(2, 16); j > 0; j--)
                    {
                        html.Append("<li>").Append(Text(random, 3, 20)).Append("</li>");
                    }

                    html.Append("</ul>\n");
                    break;

                case 4:
                    var columns = random.Next(2, 4);
                    html.Append("<table><thead><tr>");
                    for (var j = 0; j < columns; j++)
                    {
                        html.Append("<th>").Append(Text(random, 1, 3)).Append("</th>");
                    }

                    html.Append("</tr></thead><tbody>");
                    for (var j = random.Next(3, 41); j > 0; j--)
                    {
                        html.Append("<tr>");
                        for (var k = 0; k < columns; k++)
                        {
                            html.Append("<td>").Append(Text(random, 1, 8)).Append("</td>");
                        }

                        html.Append("</tr>");
                    }

                    html.Append("</tbody></table>\n");
                    break;

                case 5:
                    html.Append("<div style='break-inside: avoid; border: 1px solid #888; padding: 8px; margin: 8px 0'><p>").Append(Text(random, 20, 80)).Append("</p></div>\n");
                    break;

                case 6:
                    html.Append("<div style='columns: 2; column-gap: 24px'><p>").Append(Text(random, 40, 160)).Append("</p></div>\n");
                    break;

                case 7:
                    html.Append("<div style='display: flex; gap: 16px'><div style='flex: 1'>").Append(Text(random, 10, 60)).Append("</div><div style='flex: 1'>").Append(Text(random, 10, 60)).Append("</div></div>\n");
                    break;

                case 8:
                    // (the numbers of the markers continue on the next page)
                    html.Append(CultureInfo.InvariantCulture, $"<ol start={random.Next(1, 20)}>");
                    for (var j = random.Next(2, 16); j > 0; j--)
                    {
                        html.Append("<li>").Append(Text(random, 3, 20)).Append("</li>");
                    }

                    html.Append("</ol>\n");
                    break;

                case 9:
                    // (a heading kept with the paragraph that follows it, and a paragraph with orphans and widows)
                    html.Append("<h3 style='break-after: avoid'>").Append(Text(random, 2, 6)).Append("</h3>")
                        .Append(CultureInfo.InvariantCulture, $"<p style='orphans: {random.Next(1, 5)}; widows: {random.Next(1, 5)}'>").Append(Text(random, 30, 120)).Append("</p>\n");
                    break;

                case 10:
                    html.Append("<pre style='white-space: pre-wrap; margin: 8px 0'>");
                    for (var j = random.Next(2, 20); j > 0; j--)
                    {
                        html.Append(Text(random, 1, 12)).Append('\n');
                    }

                    html.Append("</pre>\n");
                    break;

                case 11:
                    html.Append(CultureInfo.InvariantCulture, $"<div style='display: grid; grid-template-columns: repeat({random.Next(2, 4)}, 1fr); gap: 8px'>");
                    for (var j = random.Next(2, 13); j > 0; j--)
                    {
                        html.Append(random.Next(2) == 0 ? "<div style='break-inside: avoid; border: 1px solid #888'>" : "<div style='border: 1px solid #888'>").Append(Text(random, 4, 30)).Append("</div>");
                    }

                    html.Append("</div>\n");
                    break;

                case 12:
                    html.Append("<blockquote style='margin: 8px 24px; padding: 4px 8px; border-left: 3px solid #888").Append(random.Next(2) == 0 ? "; box-decoration-break: clone" : "").Append("'><p>")
                        .Append(Text(random, 20, 100)).Append("</p></blockquote>\n");
                    break;

                case 13:
                    html.Append("<div style='columns: 2; column-gap: 24px; column-fill: auto'><p>").Append(Text(random, 40, 200)).Append("</p></div>\n");
                    break;

                default:
                    // (a content shown only when the document is printed)
                    var id = string.Create(CultureInfo.InvariantCulture, $"print-only-{i}");
                    html.Append(CultureInfo.InvariantCulture, $"<p id={id} hidden>").Append(Text(random, 5, 40)).Append("</p>\n");
                    scripts.Append(CultureInfo.InvariantCulture, $"addEventListener('beforeprint', () => document.getElementById('{id}').hidden = false);\n");
                    break;
            }
        }

        if (scripts.Length > 0)
        {
            html.Append("<script>\n").Append(scripts).Append("</script>\n");
        }

        html.Append("</body></html>\n");
        return html.ToString();
    }

    private static string Pick(Random random, string[] values) => values[random.Next(values.Length)];

    private static string Text(Random random, int minWords, int maxWords)
    {
        var count = random.Next(minWords, maxWords + 1);
        var text = new StringBuilder();
        for (var i = 0; i < count; i++)
        {
            if (i > 0)
            {
                text.Append(' ');
            }

            text.Append(Pick(random, Words));
        }

        return text.ToString();
    }
}
