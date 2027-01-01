using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Pdf;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.PdfRendering;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the rows of the documents printed to PDF, which are written from their own origin: each character of the input
/// adds a cell with a style, or starts a row. Whatever the styles of the cells, which end a row of drawings or not, the text of
/// each cell is extracted at the place of its row, in the order of the document.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int PdfRowsMaxLength = 80;
    private const int PdfRowsPageRowCount = 8;
    private const int PdfRowsRowHeight = 25;

    private static readonly string[] PdfRowsCellStyles =
    [
        "", "border: 1px solid red", "border-bottom: 1px solid #ccc", "background: #eee", "color: blue", "font-weight: bold", "font-style: italic", "opacity: 0.5",
        "color: rgb(0 0 0 / 0.5)", "-webkit-text-stroke: 1px red", "background: linear-gradient(red, blue)", "border: 2px dashed green; border-radius: 4px", "overflow: hidden",
        "text-decoration: underline", "position: relative", "transform: translateX(1px)", "box-shadow: 1px 1px 2px black", "color: transparent",
    ];

    private static string[] PdfRowsTokens => [.. Enumerable.Range(0, PdfRowsCellStyles.Length).Select(static i => ((char)('a' + i)).ToString()), "|"];

    [FuzzTarget("webplatform-pdf-rows")]
    [FuzzSeedSource(nameof(GetPdfRowsSeeds))]
    [FuzzDictionary(nameof(PdfRowsTokens))]
    public static void PdfRows(string input)
    {
        if (input.Length > PdfRowsMaxLength)
        {
            input = input[..PdfRowsMaxLength];
        }

        var html = new StringBuilder("<!DOCTYPE html><style>@page { size: 2000px 200px; margin: 0 } body { margin: 0 } section { height: 25px; display: flex } div { width: 24px; height: 25px; box-sizing: border-box; font: 8px/10px sans-serif }</style><section>");
        var rows = new List<int> { 0 };
        var strokedTexts = new HashSet<string>(StringComparer.Ordinal);
        foreach (var c in input)
        {
            if (c == '|')
            {
                html.Append("</section><section>");
                rows.Add(0);
            }
            else if (c >= 'a' && c - 'a' < PdfRowsCellStyles.Length)
            {
                if (PdfRowsCellStyles[c - 'a'].Contains("text-stroke", StringComparison.Ordinal))
                {
                    strokedTexts.Add(GetText(rows.Count - 1, rows[^1]));
                }

                html.Append(CultureInfo.InvariantCulture, $"<div style='{PdfRowsCellStyles[c - 'a']}'>{GetText(rows.Count - 1, rows[^1])}</div>");
                rows[^1]++;
            }
        }

        html.Append("</section>");
        using var context = new BrowsingContext(new BrowsingContextOptions { TimeProvider = FrozenTimeProvider.Instance });
        context.Navigate("https://example.com/", _ => html.ToString());
        var pdf = PdfDocument.Open(context.PrintToPdf().ToByteArray());

        FuzzAssert.True(!PdfAccessibilityInspector.Inspect(pdf).Issues.Any(issue => issue.Kind is PdfAccessibilityIssueKind.UntaggedContent), $"A content is not tagged: {html}");
        var words = new Dictionary<string, (int Page, double Top)>(StringComparer.Ordinal);
        for (var i = 0; i < pdf.Pages.Count; i++)
        {
            foreach (var word in pdf.Pages[i].ExtractTextLayout().Lines.SelectMany(line => line.Words))
            {
                words[word.Text] = (i, (pdf.Pages[i].MediaBox.Top - word.Bounds.Top) * 96 / 72);
            }
        }

        for (var row = 0; row < rows.Count; row++)
        {
            for (var column = 0; column < rows[row]; column++)
            {
                // A stroked text is drawn twice, and is extracted as one word with both
                if (strokedTexts.Contains(GetText(row, column)))
                    continue;

                FuzzAssert.True(words.TryGetValue(GetText(row, column), out var place), $"The text {GetText(row, column)} is missing: {html}");
                var top = place.Top - (row % PdfRowsPageRowCount * PdfRowsRowHeight);
                FuzzAssert.True(place.Page == row / PdfRowsPageRowCount && top is > -5 and < 15, $"The text {GetText(row, column)} is on the page {place.Page} at {place.Top}: {html}");
            }
        }

        static string GetText(int row, int column) => string.Create(CultureInfo.InvariantCulture, $"{row}x{column}");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetPdfRowsSeeds()
    {
        yield return ("texts", "aaaaa|aaaaa|aaaaa"u8.ToArray());
        yield return ("borders", "bbbbb|ccccc|lllll"u8.ToArray());
        yield return ("pages", "cccc|cccc|cccc|cccc|cccc|cccc|cccc|cccc|cccc|cccc"u8.ToArray());
        yield return ("backgrounds", "ddddd|aaaaa|ddddd"u8.ToArray());
        yield return ("interrupted", "aaaajaaaa|aaaahaaaa|aaaakaaaa|bbbbpbbbb|aaaaqaaaa|aaaaraaaa"u8.ToArray());
        yield return ("styles", "abcdefghijklmnopqr|abcdefghijklmnopqr"u8.ToArray());
        yield return ("scopes", "nnnnn|ooooo|mmmmm|lllll"u8.ToArray());
        yield return ("short", "a|bb|ccc|dddd"u8.ToArray());
    }
}
