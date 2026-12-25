using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the tables broken by the pages: the input is decoded to the height of the pages, the options of the table (the
/// borders, a repeated header and footer, the contents of the cells in columns, or in flex items that avoid the breaks), and its rows (a style, then the number of rows each cell spans, its alignment, its padding and its
/// number of words). A page is taller than any line of the table, with its padding: no line is sliced by a break, so each word is in one page,
/// inside the page.
/// A cell broken by a page is not aligned: its first word, when it is in the page where the cell starts, is at the start of its content.
/// In each page, the footer and its repeated copy follow the rows of the body, and the words of the body follow the header and its repeated copy.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int PagedTablesMaxRows = 30;
    private const int PagedTablesColumnCount = 3;

    private static readonly string[] PagedTablesStyles = ["border-spacing: 2px", "border-collapse: collapse", "border-spacing: 6px"];
    private static readonly string[] PagedTablesRowStyles = ["", "height: 40px", "break-inside: avoid", "vertical-align: bottom"];
    private static readonly string[] PagedTablesCellAlignments = ["", "vertical-align: top", "vertical-align: bottom", "vertical-align: baseline"];
    private static readonly string[] PagedTablesCellPaddings = ["", "padding: 0", "padding: 12px 2px", "padding: 12px 2px 0"];
    private static readonly int[] PagedTablesRowSpans = [1, 1, 1, 1, 2, 3, 8, 20];
    private static readonly int[] PagedTablesWordCounts = [1, 1, 2, 12];

    [FuzzTarget("webplatform-paged-tables")]
    [FuzzSeedSource(nameof(GetPagedTablesSeeds))]
    public static void PagedTables(ReadOnlySpan<byte> data)
    {
        var position = 0;
        int Next(ReadOnlySpan<byte> input) => position < input.Length ? input[position++] : 0;

        var height = 100 + Next(data);
        var options = Next(data);
        var wordCount = 0;
        var html = new StringBuilder();
        html.Append(CultureInfo.InvariantCulture, $"<!DOCTYPE html><style>@page {{ size: 320px {height}px; margin: 0 }} td {{ border: 1px solid; width: 90px }}</style><table style='{PagedTablesStyles[options % PagedTablesStyles.Length]}'>");
        if ((options & 0x80) != 0)
        {
            html.Append("<thead><tr style='height: 15px'><td></td></tr></thead>");
        }

        if ((options & 0x40) != 0)
        {
            html.Append("<tfoot><tr style='height: 15px'><td></td></tr></tfoot>");
        }

        var hasColumns = (options & 0x10) != 0;
        var hasItems = !hasColumns && (options & 0x08) != 0;

        // (the rows that the cells of each column still span)
        Span<int> covered = stackalloc int[PagedTablesColumnCount];
        for (var row = 0; row < PagedTablesMaxRows && position < data.Length; row++)
        {
            html.Append("<tr style='").Append(PagedTablesRowStyles[Next(data) % PagedTablesRowStyles.Length]).Append("'>");
            for (var column = 0; column < PagedTablesColumnCount; column++)
            {
                if (covered[column] > 0)
                {
                    covered[column]--;
                    continue;
                }

                var cell = Next(data);
                var rowSpan = PagedTablesRowSpans[cell & 7];
                covered[column] = rowSpan - 1;
                html.Append(CultureInfo.InvariantCulture, $"<td rowspan={rowSpan} style='{PagedTablesCellAlignments[(cell >> 3) & 3]}; {PagedTablesCellPaddings[(cell >> 5) & 3]}'>{(hasColumns ? "<div style='columns: 2; column-gap: 0'>" : hasItems ? "<div style='display: flex; align-items: flex-end'><div>" : "")}");
                var words = Next(data);
                for (var i = PagedTablesWordCounts[words & 3] * (hasColumns ? 5 : 1); i > 0; i--)
                {
                    html.Append(CultureInfo.InvariantCulture, $"w{wordCount++} ");
                }

                if (hasItems)
                {
                    // (one word per line: a second item shorter than the first one, or taller, which a page break may push to the next page)
                    html.Append("</div><div style='break-inside: avoid; width: 20px'>");
                    for (var i = (words >> 2) & 3; i >= 0; i--)
                    {
                        html.Append(CultureInfo.InvariantCulture, $"w{wordCount++} ");
                    }

                    html.Append("</div>");
                }

                html.Append(hasColumns || hasItems ? "</div></td>" : "</td>");
            }

            html.Append("</tr>");
        }

        html.Append("</table>");
        using var context = new BrowsingContext(new BrowsingContextOptions { TimeProvider = FrozenTimeProvider.Instance });
        var document = context.Navigate("https://example.com/", _ => html.ToString());
        using var session = document.BeginPrint(new PrintOptions { PageWidth = 320, PageHeight = height });
        var counts = new int[wordCount];
        foreach (var page in session.GetPages())
        {
            CountWords(page.Content);

            // The footer, and its copy repeated at the end of the page, follow the rows of the body in the page: it covers none of
            // them, and the footer of the table is not broken before the end of its body. The words of the body are after the header
            // and its copy
            var headerEnd = double.NegativeInfinity;
            var wordsStart = double.PositiveInfinity;
            var rowsEnd = double.NegativeInfinity;
            var footerStart = double.PositiveInfinity;
            FindSections(page.Content, top: 0, isInBody: false);
            FuzzAssert.True(footerStart >= rowsEnd - 0.01, string.Create(CultureInfo.InvariantCulture, $"The footer starts at {footerStart} before the end of a row at {rowsEnd} in the page {page.Index}: {html}"));
            FuzzAssert.True(wordsStart >= headerEnd - 0.01, string.Create(CultureInfo.InvariantCulture, $"A word at {wordsStart} covers the header that ends at {headerEnd} in the page {page.Index}: {html}"));

            void FindSections(Fragment fragment, double top, bool isInBody)
            {
                top += fragment.Offset.Y;
                switch (fragment)
                {
                    case BoxFragment { Box: { Element.LocalName: "tbody", PseudoElement: null } }:
                        isInBody = true;
                        break;
                    case BoxFragment { Box: { Element.LocalName: "tr", PseudoElement: null } } when isInBody:
                        rowsEnd = Math.Max(rowsEnd, top + fragment.Size.Height);
                        break;
                    case BoxFragment { Box: { Element.LocalName: "td", PseudoElement: null }, IsFirstFragment: true, IsLastFragment: false } cell when isInBody && !hasItems && FindFirstWord(cell, 0) is { } firstWord:
                        // (a cell broken by the page: its contents are not aligned)
                        FuzzAssert.True(firstWord <= cell.Border.Top + cell.Padding.Top + 0.01, string.Create(CultureInfo.InvariantCulture, $"The contents of a broken cell start at {firstWord} in the page {page.Index}: {html}"));
                        break;
                    case BoxFragment { Box: { Element.LocalName: "thead", PseudoElement: null } }:
                        headerEnd = Math.Max(headerEnd, top + fragment.Size.Height);
                        break;
                    case TextFragment when isInBody:
                        FuzzAssert.True(top >= -0.01 && top + fragment.Size.Height <= height + 0.01, string.Create(CultureInfo.InvariantCulture, $"A word at {top} is outside of the page {page.Index}: {html}"));
                        wordsStart = Math.Min(wordsStart, top);
                        break;
                    case BoxFragment { Box: { Element.LocalName: "tfoot", PseudoElement: null } }:
                        footerStart = Math.Min(footerStart, top);
                        break;
                }

                foreach (var child in fragment.ChildrenSpan)
                {
                    FindSections(child, top, isInBody);
                }
            }
        }

        for (var i = 0; i < counts.Length; i++)
        {
            FuzzAssert.True(counts[i] == 1, $"The word w{i} is displayed {counts[i]} times: {html}");
        }

        // Returns the position of the first line of a cell
        static double? FindFirstWord(Fragment fragment, double top)
        {
            double? result = null;
            foreach (var child in fragment.ChildrenSpan)
            {
                var childTop = top + child.Offset.Y;
                var position = child is BoxFragment ? FindFirstWord(child, childTop) : childTop;
                result = result < position ? result : position ?? result;
            }

            return result;
        }

        void CountWords(Fragment fragment)
        {
            if (fragment is TextFragment text)
            {
                foreach (var word in text.Run.Data[text.Start..text.End].Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    counts[int.Parse(word.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture)]++;
                }
            }

            foreach (var child in fragment.ChildrenSpan)
            {
                CountWords(child);
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetPagedTablesSeeds()
    {
        // A cell that spans 20 rows, aligned in the middle, at the bottom and at the top, beside rows of one line
        foreach (var alignment in new byte[] { 0, 1, 2 })
        {
            byte[] rows = [0, (byte)(7 | (alignment << 3)), 0, 0, 0, 0, 0, .. Enumerable.Repeat<byte[]>([0, 0, 0, 0, 0], 19).SelectMany(row => row)];
            yield return ("paged-tables-rowspan-" + alignment.ToString(CultureInfo.InvariantCulture), [50, 0, .. rows]);
        }

        // Short cells beside a cell of 12 words, with a repeated header
        yield return ("paged-tables-aligned-cells", [20, 0x81, .. Enumerable.Repeat<byte[]>([0, 0x40, 0, 0x10, 0, 0x08, 3], 12).SelectMany(row => row)]);

        // Rows that avoid breaks inside them, whose first cell spans 3 rows and is aligned at the top: the pages break between the
        // groups of rows (a break between the rows that the cell spans breaks it)
        yield return ("paged-tables-avoid-rowspan", [100, 0x01, .. Enumerable.Range(0, 30).SelectMany(row => row % 3 == 0 ? new byte[] { 2, 5 | (1 << 3) | (1 << 5), 0, 0, 0, 0, 0 } : [2, 0, 0, 0, 0])]);

        // Cells that span 8 rows beside rows of one word, with a repeated header and footer: the footer follows the last row of
        // each page
        yield return ("paged-tables-rowspan-footer", [90, 0xC1, .. Enumerable.Range(0, 30).SelectMany(row => row % 8 == 0 ? new byte[] { 0, 6 | (1 << 5), 0, 0, 0, 0, 0 } : [0, 0, 0, 0, 0])]);

        // Cells of 60 words in two columns, with a repeated header and footer: the columns continue between them in the next pages
        yield return ("paged-tables-columns", [60, 0xD1, .. Enumerable.Repeat<byte[]>([0, 0x08, 3, 0, 0, 0x10, 2], 6).SelectMany(row => row)]);

        // Cells of one word, aligned in the middle and at the bottom, beside cells of 12 words that the pages break
        yield return ("paged-tables-broken-aligned-cells", [30, 1, .. Enumerable.Repeat<byte[]>([0, 0x08, 3, 0, 0, 0x10, 0], 10).SelectMany(row => row)]);

        // Cells of flex items aligned at their end, with a repeated header and footer: the items that do not fit at the end of a page
        // are at the start of the next one, between the header and the footer
        yield return ("paged-tables-flex-items", [30, 0xC9, .. Enumerable.Repeat<byte[]>([0, 0x08, 0x0F, 0, 0x04, 0, 0x08], 8).SelectMany(row => row)]);

        // Rows without a cell of their own: all the cells span the next rows
        yield return ("paged-tables-empty-rows", [70, 1, .. Enumerable.Repeat<byte[]>([1, 0, 3, 0, 0, 0, 0, 0, 0x15, 0, 0x0D, 2, 5, 0, 0, 0], 6).SelectMany(row => row)]);
    }
}
