using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the pages of another inline size (the content of a page whose page area has another inline size is laid out
/// again in it, from the break): the input is decoded to the sizes of the first page and of the next ones, a container of rows
/// (a table without a header, with a repeated header or with a header too tall to be repeated, a column flex container, a grid
/// with a fixed or an automatic number of columns, a row flex container that wraps, a block, a table row whose rows are its cells,
/// a single-line row flex container whose rows are its items) and its rows (their block sizes,
/// whether they avoid breaks, a paragraph), followed by a paragraph or not; the second target has rows whose items are aligned in them or span the next rows, whose first pages may not follow their order, and the
/// fourth one rows whose layout depends on the inline size (see <see cref="PagedInlineSizeReflowedRows"/>), the fifth one a
/// multi-column container (see <see cref="PagedInlineSizeColumns"/>). Each row is in a page, the first pages of the rows follow their order, each word of
/// the paragraphs is laid out once, the rectangles of the fragments are finite, and in the fifth target a short row that avoids
/// breaks is in a single fragment. The third target has monolithic content that
/// the breaks slice (see <see cref="PagedInlineSizeSliced"/>).
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int PagedInlineSizeMaxRows = 12;
    private const double PagedInlineSizeTolerance = 0.01;

    /// <summary>The containers of the rows: the opening markup, the markup of a row (its id, its style and its content), the closing markup.</summary>
    private static readonly (string Start, string Row, string End)[] PagedInlineSizeContainers =
    [
        ("<table style='width: 100%; border-spacing: 0'><tbody>", "<tr id={0} style='{1}'><td>{2}</td></tr>", "</tbody></table>"),
        ("<table style='width: 100%; border-spacing: 0'><thead><tr style='height: 15px'><td></td></tr></thead><tbody>", "<tr id={0} style='{1}'><td>{2}</td></tr>", "</tbody></table>"),
        ("<div style='display: flex; flex-direction: column'>", "<div id={0} style='{1}'>{2}</div>", "</div>"),
        ("<div style='display: grid; grid-template-columns: 1fr 1fr'>", "<div id={0} style='{1}'>{2}</div>", "</div>"),
        ("<div style='display: grid; grid-template-columns: repeat(auto-fill, 90px)'>", "<div id={0} style='{1}'>{2}</div>", "</div>"),
        ("<div style='display: flex; flex-wrap: wrap'>", "<div id={0} style='width: 90px; {1}'>{2}</div>", "</div>"),
        ("<div>", "<div id={0} style='{1}'>{2}</div>", "</div>"),

        // (a header that avoids breaks and is not repeated, when it is taller than a quarter of the page)
        ("<table style='width: 100%; border-spacing: 0'><thead style='break-inside: avoid'><tr style='height: 60px'><td></td></tr></thead><tbody>", "<tr id={0} style='{1}'><td>{2}</td></tr>", "</tbody></table>"),

        // (the items of one row, side by side: the cells of a table row, the items of a single-line flex container)
        ("<table style='width: 100%; border-spacing: 0'><tr>", "<td id={0} style='{1}'>{2}</td>", "</tr></table>"),
        ("<div style='display: flex'>", "<div id={0} style='flex: 1 1 0; {1}'>{2}</div>", "</div>"),
    ];

    /// <summary>
    /// The containers of the target of the rows whose items are aligned in them or span the next rows: the items of a flex
    /// container or of a grid aligned in their row (every second or third item), the items of a grid that span two rows (every
    /// third item), and the cells of a table that span two rows.
    /// </summary>
    private static readonly (string Start, string Row, string End)[] PagedInlineSizeRowContainers =
    [
        ("<style>#c > :nth-child(2n) { align-self: center }</style><div id=c style='display: flex'>", "<div id={0} style='flex: 1 1 0; min-width: 0; {1}'>{2}</div>", "</div>"),
        ("<style>#c > :nth-child(2n) { align-self: end } #c > :nth-child(3n) { grid-row: span 2 }</style><div id=c style='display: grid; grid-template-columns: 1fr 1fr'>", "<div id={0} style='{1}'>{2}</div>", "</div>"),
        ("<style>#c > :nth-child(3n) { align-self: flex-end }</style><div id=c style='display: flex; flex-wrap: wrap'>", "<div id={0} style='width: 90px; {1}'>{2}</div>", "</div>"),
        ("<style>#c > * { align-self: center }</style><div id=c style='display: grid; grid-template-columns: repeat(auto-fill, 90px)'>", "<div id={0} style='{1}'>{2}</div>", "</div>"),
        ("<table style='width: 100%; border-spacing: 0'>", "<tr><td id={0} rowspan=2 style='{1}'>{2}</td><td></td></tr>", "</table>"),
    ];

    /// <summary>
    /// The containers of the target of the rows whose layout depends on the inline size: a flex container that wraps whose items
    /// shrink (the items of a broken flex line stay in one line), a grid with <c>auto-fill</c> columns whose items span two rows
    /// (every third item) or are in a definite column (every fourth item), and a grid whose items are subgrids of two rows (every
    /// third item), a dense grid with <c>auto-fill</c> columns with a header in its first row whose items span two columns (every
    /// fifth item), a grid whose items have rows of their own (a column flex container, a grid) before their paragraph, and grid
    /// and flex rows whose items have a row of their own beside their paragraph (a grid, a table row, a flex line). The number of
    /// containers keeps the inputs of the regressions on their container.
    /// </summary>
    private static readonly (string Start, string Row, string End)[] PagedInlineSizeReflowedRowContainers =
    [
        ("<div style='display: flex; flex-wrap: wrap'>", "<div id={0} style='flex: 0 1 90px; min-width: 0; {1}'>{2}</div>", "</div>"),
        ("<style>#c > :nth-child(3n) { grid-row: span 2 }</style><div id=c style='display: grid; grid-template-columns: repeat(auto-fill, 90px); align-items: start'>", "<div id={0} style='{1}'>{2}</div>", "</div>"),
        ("<style>#c > :nth-child(4n) { grid-column: 2 }</style><div id=c style='display: grid; grid-template-columns: repeat(auto-fill, 90px)'>", "<div id={0} style='{1}'>{2}</div>", "</div>"),
        ("<style>#c > :nth-child(3n) { grid-row: span 2; display: grid; grid-template-rows: subgrid }</style><div id=c style='display: grid; grid-template-columns: 1fr 1fr; align-items: start'>", "<div id={0} style='{1}'>{2}</div>", "</div>"),
        ("<style>#c > :nth-child(5n) { grid-column: span 2 }</style><div id=c style='display: grid; grid-template-columns: repeat(auto-fill, 90px); grid-auto-flow: row dense'><div style='grid-row: 1; grid-column: 1 / -1; height: 20px'></div>", "<div id={0} style='{1}'>{2}</div>", "</div>"),
        ("<style>#c > :nth-child(2n) > div { display: grid; grid-template-columns: 1fr 1fr }</style><div id=c style='display: grid; grid-template-columns: 1fr 1fr; align-items: start'>", "<div id={0} style='{1}'><div style='display: flex; flex-direction: column'><div style='height: 40px'></div><div style='height: 40px'></div><div>{2}</div></div></div>", "</div>"),
        ("<div id=c style='display: grid; grid-template-columns: 1fr 1fr; align-items: start'>", "<div id={0} style='{1}'><div style='display: grid; grid-template-columns: 1fr 1fr; align-items: start'><div>{2}</div><div style='height: 50px'></div></div></div>", "</div>"),
        ("<style>#c > :nth-child(2n) > table { display: flex }</style><div id=c style='display: flex; align-items: flex-start'>", "<div id={0} style='flex: 1 1 0; min-width: 0; {1}'><table style='width: 100%; border-spacing: 0'><tr><td style='padding: 0'>{2}</td><td style='padding: 0; width: 30%'><div style='height: 40px'></div></td></tr></table></div>", "</div>"),
    ];

    /// <summary>
    /// The containers of the target of the multi-column containers: the columns of a page of another inline size continue the
    /// columns of the previous page in its inline size (a fixed number of columns, with edges or not, after other content or
    /// not, columns of a fixed width, filled sequentially, column spanners, a definite or maximum block size, rows of columns of a
    /// fixed block size), whose content is
    /// blocks, a column flex container, the rows of a table or of a grid, the lines of a flex container that wraps, the cells of
    /// a table row, the items of a single-line flex container, absolutely positioned boxes, a nested multi-column container, a
    /// container nested in the items of a grid row.
    /// </summary>
    private static readonly (string Start, string Row, string End)[] PagedInlineSizeColumnContainers =
    [
        ("<div style='columns: 2; column-gap: 10px'>", "<div id={0} style='{1}'>{2}</div>", "</div>"),
        ("<div style='height: 30px'></div><div style='columns: 3; column-gap: 0; border-top: 5px solid; padding: 3px 0 7px'>", "<div id={0} style='{1}'>{2}</div>", "</div><div style='height: 20px'></div>"),
        ("<div style='column-width: 60px; column-gap: 5px'>", "<div id={0} style='{1}'>{2}</div>", "</div>"),
        ("<div style='columns: 2; column-fill: auto'>", "<div id={0} style='{1}'>{2}</div>", "</div>"),
        ("<div style='padding: 5px; border: 1px solid'><div style='columns: 2'><div style='display: flex; flex-direction: column'>", "<div id={0} style='{1}'>{2}</div>", "</div></div></div>"),
        ("<div style='columns: 2'><table style='width: 100%; border-spacing: 0'>", "<tr id={0} style='{1}'><td>{2}</td></tr>", "</table></div>"),
        ("<div style='columns: 2'><div style='display: grid; grid-template-columns: 1fr 1fr'>", "<div id={0} style='{1}'>{2}</div>", "</div></div>"),
        ("<style>#c > :nth-child(4n) { column-span: all }</style><div id=c style='columns: 2'>", "<div id={0} style='{1}'>{2}</div>", "</div>"),
        ("<div style='columns: 2; height: 400px'>", "<div id={0} style='{1}'>{2}</div>", "</div>"),
        // (the items of a flex line do not avoid breaks, have no orphans and widows, and are not empty: an item that avoids them may
        // be pushed alone to the next column, after the next item of its line, and an empty line after it stays in the previous
        // column)
        ("<style>#c > * { break-inside: auto !important; orphans: 1; widows: 1 }</style><div style='columns: 2'><div id=c style='display: flex; flex-wrap: wrap'>", "<div id={0} style='width: 45px; min-height: 1px; {1}'>{2}</div>", "</div></div>"),

        // (the items of one row, side by side: the cells of a table row, the items of a single-line flex container)
        ("<div style='columns: 2'><table style='width: 100%; border-spacing: 0'><tr>", "<td id={0} style='{1}'>{2}</td>", "</tr></table></div>"),
        ("<div style='columns: 2'><div style='display: flex'>", "<div id={0} style='flex: 1 1 0; min-width: 0; {1}'>{2}</div>", "</div></div>"),
        ("<div style='columns: 2; column-gap: 0; max-height: 250px'>", "<div id={0} style='{1}'>{2}</div>", "</div>"),

        // (absolutely positioned boxes in the columns: in a row, from the container itself, at their static position; a multi-column
        // container in the columns)
        ("<div style='columns: 2'>", "<div id={0} style='position: relative; {1}'><div style='position: absolute; top: 5px; width: 10px; height: 30px'></div>{2}</div>", "</div>"),
        ("<div style='columns: 2; position: relative'><div style='position: absolute; top: 250px; width: 20px; height: 100px'></div>", "<div id={0} style='{1}'>{2}</div>", "</div>"),
        ("<div style='columns: 2'><div style='height: 40px'></div><div style='columns: 2; column-gap: 0'>", "<div id={0} style='{1}'>{2}</div>", "</div></div>"),
        ("<div style='columns: 2'>", "<div id={0} style='{1}'>{2}</div><div style='position: absolute; width: 10px; height: 30px'></div>", "</div>"),
        ("<div style='position: relative'><div style='columns: 2'>", "<div id={0} style='{1}'>{2}</div><div style='position: absolute; width: 10px; height: 30px'></div>", "</div></div>"),
        ("<div style='columns: 2; position: relative'>", "<div id={0} style='{1}'>{2}</div><div style='position: absolute; width: 10px; height: 60px'></div>", "</div>"),

        // (rows of columns of a fixed block size, which wrap or not)
        ("<div style='columns: 2; column-height: 120px'>", "<div id={0} style='{1}'>{2}</div>", "</div>"),
        ("<div style='columns: 2; column-height: 170px; column-wrap: wrap; row-gap: 10px'>", "<div id={0} style='{1}'>{2}</div>", "</div>"),

        // (a grid, or a column flex container, in an item of a grid row, beside a paragraph whose first line starts lower: the
        // block size of the item is measured again with the space added before the rest of its content)
        (PagedInlineSizeNestedItemsStart, "<div style='padding-top: 40px; line-height: 3'>XXXX XXXX XXXX XXXX XXXX XXXX XXXX XXXX</div><div style='display: grid'><div id={0} style='line-height: 2; {1}'>{2}</div></div>", "</div></div>"),
        (PagedInlineSizeNestedItemsStart, "<div style='padding-top: 40px; line-height: 3'>XXXX XXXX XXXX XXXX XXXX XXXX XXXX XXXX</div><div style='display: flex; flex-direction: column'><div id={0} style='line-height: 2; {1}'>{2}</div></div>", "</div></div>"),

        // (rows whose first item starts lower than its content, beside an empty item, in balanced columns: the lines that do not fit
        // at the end of a page are in the columns that are balanced on the next one)
        ("<div style='columns: 2; column-gap: 0'><div style='display: grid; grid-template-columns: 1fr 1fr'>", "<div id={0} style='padding-top: 40px; line-height: 3; {1}'>{2}</div><div></div>", "</div></div>"),
        ("<div style='columns: 2; column-gap: 0'><div style='display: flex; flex-wrap: wrap'>", "<div id={0} style='width: 50%; flex: none; line-height: 3; {1}'>{2}</div><div style='width: 50%; flex: none'></div>", "</div></div>"),
        ("<div style='columns: 2; column-gap: 0'><table style='width: 100%; table-layout: fixed; border-spacing: 0'>", "<tr><td style='padding: 40px 0 0'><div id={0} style='line-height: 3; {1}'>{2}</div><td>", "</table></div>"),
    ];

    private const string PagedInlineSizeNestedItemsStart = "<div style='columns: 2; column-gap: 0'><div style='display: grid; grid-template-columns: 1fr 1fr'>";

    /// <summary>Decodes the input to a document whose first page has another inline size than the next ones, and checks its pages.</summary>
    [FuzzTarget("webplatform-paged-inline-size")]
    [FuzzSeedSource(nameof(GetPagedInlineSizeSeeds))]
    [FuzzDictionary(nameof(PagedInlineSizeTokens))]
    public static void PagedInlineSize(ReadOnlySpan<byte> data) => PagedInlineSize(data, PagedInlineSizeContainers, rowsFollowTheirOrder: true);

    /// <summary>Decodes the input to a document whose first page has another inline size than the next ones, with rows whose items are aligned in them or span the next rows, and checks its pages.</summary>
    [FuzzTarget("webplatform-paged-inline-size-rows")]
    [FuzzSeedSource(nameof(GetPagedInlineSizeRowSeeds))]
    [FuzzDictionary(nameof(PagedInlineSizeTokens))]
    public static void PagedInlineSizeRows(ReadOnlySpan<byte> data) => PagedInlineSize(data, PagedInlineSizeRowContainers, rowsFollowTheirOrder: false);

    /// <summary>Decodes the input to a document whose first page has another inline size than the next ones, with rows whose layout depends on the inline size, and checks its pages.</summary>
    [FuzzTarget("webplatform-paged-inline-size-reflowed-rows")]
    [FuzzSeedSource(nameof(GetPagedInlineSizeReflowedRowSeeds))]
    [FuzzDictionary(nameof(PagedInlineSizeTokens))]
    public static void PagedInlineSizeReflowedRows(ReadOnlySpan<byte> data) => PagedInlineSize(data, PagedInlineSizeReflowedRowContainers, rowsFollowTheirOrder: false);

    /// <summary>Decodes the input to a document whose first page has another inline size than the next ones, with a multi-column container, and checks its pages.</summary>
    [FuzzTarget("webplatform-paged-inline-size-columns")]
    [FuzzSeedSource(nameof(GetPagedInlineSizeColumnSeeds))]
    [FuzzDictionary(nameof(PagedInlineSizeTokens))]
    public static void PagedInlineSizeColumns(ReadOnlySpan<byte> data) => PagedInlineSize(data, PagedInlineSizeColumnContainers, rowsFollowTheirOrder: true, checksAvoidingRows: true);

    /// <param name="data">The input.</param>
    /// <param name="containers">The containers of the rows.</param>
    /// <param name="rowsFollowTheirOrder">Whether the first pages of the rows follow their order.</param>
    /// <param name="checksAvoidingRows">
    /// Whether a row that avoids breaks inside it is in a single fragment when it is a block of a container whose block size
    /// is automatic (not a grid, flex or table item, nor a box with an absolutely positioned child, nor in rows of a fixed
    /// block size), without a paragraph, taller than 2px and not taller than a third of the page (and than 100px): it fits in
    /// a column of a page. The rows of columns of a nested container that continue after the end of the content of its outer
    /// strip are not slivers of 1px, and are balanced from where the content of the container continues (see
    /// <c>ColumnBreaker.NestedColumnsCursor</c>).
    /// </param>
    private static void PagedInlineSize(ReadOnlySpan<byte> data, (string Start, string Row, string End)[] containers, bool rowsFollowTheirOrder, bool checksAvoidingRows = false)
    {
        var position = 0;
        byte Next(ReadOnlySpan<byte> input) => position < input.Length ? input[position++] : (byte)0;

        // (the sizes of the pages are multiples of 5px, from 25px to 520px)
        var firstWidth = ((Next(data) % 100) + 5) * 5;
        var width = ((Next(data) % 100) + 5) * 5;
        var height = ((Next(data) % 100) + 5) * 5;
        var (start, row, end) = containers[Next(data) % containers.Length];
        checksAvoidingRows &= row == "<div id={0} style='{1}'>{2}</div>" && !start.Contains("display:", StringComparison.Ordinal) && !start.Contains("<table", StringComparison.Ordinal) && !start.Contains("column-height", StringComparison.Ordinal)
            && !start.Contains("; height:", StringComparison.Ordinal) && !start.Contains("max-height", StringComparison.Ordinal);
        var rowCount = (Next(data) % PagedInlineSizeMaxRows) + 1;
        var rowBlockSizes = new int[rowCount];
        var markup = new StringBuilder(string.Create(CultureInfo.InvariantCulture, $"<!DOCTYPE html><style>body {{ margin: 0; font: 10px/1 Ahem }} @page {{ size: {width}px {height}px; margin: 0 }} @page :first {{ size: {firstWidth}px {height}px }}</style>"));
        markup.Append(start);

        // (the words of the containers whose rows have a paragraph beside them)
        var words = rowCount * (row.Split("XXXX").Length - 1);
        for (var i = 0; i < rowCount; i++)
        {
            var flags = Next(data);
            rowBlockSizes[i] = Next(data) % 200;
            var style = string.Create(CultureInfo.InvariantCulture, $"height: {rowBlockSizes[i]}px{((flags & 1) != 0 ? "; break-inside: avoid" : "")}");
            var wordCount = (flags & 2) != 0 ? Next(data) % 40 : 0;
            if (wordCount > 0)
            {
                // (the row grows with its paragraph)
                style = (flags & 1) != 0 ? "break-inside: avoid" : "";
                rowBlockSizes[i] = -1;
            }

            words += wordCount;
            var content = string.Join(' ', Enumerable.Repeat("XXXX", wordCount));
            markup.Append(string.Format(CultureInfo.InvariantCulture, row, "r" + i.ToString(CultureInfo.InvariantCulture), style, content));
        }

        markup.Append(end);

        // (a paragraph after the container: a page of another inline size that starts in the container, which cannot continue
        // there, is split after it, the paragraph being laid out in its page area)
        var afterWords = Next(data) % 40;
        if (afterWords > 0)
        {
            markup.Append(string.Create(CultureInfo.InvariantCulture, $"<p id=after style='margin: 0'>{string.Join(' ', Enumerable.Repeat("XXXX", afterWords))}</p>"));
            words += afterWords;
        }

        using var context = new BrowsingContext();
        var document = context.Navigate("https://example.com/", _ => markup.ToString());
        context.EventLoop.RunUntilIdle();
        using var session = document.BeginPrint(new PrintOptions { PageWidth = width, PageHeight = height });
        var pages = session.GetPages();
        FuzzAssert.True(pages.Count > 0, "the document has a page");

        // The first page of each row, and the words of the text fragments
        var firstPages = new int?[rowCount];
        var fragmentCounts = new int[rowCount];
        var avoidsBreaks = new bool[rowCount];
        var laidOutWords = 0;
        (int Page, double Bottom) contentEnd = (0, double.NegativeInfinity);
        (int Page, double Top)? afterStart = null;
        foreach (var page in pages)
        {
            Visit(page.Content, page.Index, top: 0, isAfter: false);
        }

        // The paragraph after the columns is below their text (the rest of a row that is balanced in columns that are too short
        // continues over it)
        var checksOverlap = start.StartsWith("<div style='columns: 2; column-gap: 0'><", StringComparison.Ordinal) && !start.Contains("position:", StringComparison.Ordinal) && !row.Contains("position:", StringComparison.Ordinal);
        if (checksOverlap && afterStart is { } paragraphStart)
        {
            FuzzAssert.True(contentEnd.Page < paragraphStart.Page || (contentEnd.Page == paragraphStart.Page && contentEnd.Bottom <= paragraphStart.Top + PagedInlineSizeTolerance),
                string.Create(CultureInfo.InvariantCulture, $"the text of the columns ends (page {contentEnd.Page}, {contentEnd.Bottom}px) before the next paragraph (page {paragraphStart.Page}, {paragraphStart.Top}px): {markup}"));
        }

        var previous = 0;
        for (var i = 0; i < rowCount; i++)
        {
            FuzzAssert.True(firstPages[i] is not null, string.Create(CultureInfo.InvariantCulture, $"the row {i} is in a page: {markup}"));
            // (an item aligned in its row may start in a page after the one of the next item)
            FuzzAssert.True(!rowsFollowTheirOrder || firstPages[i] >= previous, string.Create(CultureInfo.InvariantCulture, $"the row {i} starts in a page after the one of the previous row: {markup}"));
            previous = firstPages[i]!.Value;
            FuzzAssert.True(!checksAvoidingRows || !avoidsBreaks[i] || rowBlockSizes[i] <= 2 || rowBlockSizes[i] > Math.Min(100, height / 3) || fragmentCounts[i] == 1,
                string.Create(CultureInfo.InvariantCulture, $"the row {i} that avoids breaks and fits in a page is in a single fragment ({fragmentCounts[i]} fragments): {markup}"));
        }

        FuzzAssert.Equal(words, laidOutWords, $"the number of words laid out in the pages: {markup}");

        void Visit(Fragment fragment, int index, double top, bool isAfter)
        {
            FuzzAssert.True(double.IsFinite(fragment.Offset.X) && double.IsFinite(fragment.Offset.Y) && double.IsFinite(fragment.Size.Width) && double.IsFinite(fragment.Size.Height), "the rectangle of a fragment is finite");
            if (fragment is BoxFragment { Box: { Element: { } element, PseudoElement: null } box } && element.Id is ['r', .. var number] && int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var rowIndex) && rowIndex < rowCount)
            {
                firstPages[rowIndex] ??= index;
                fragmentCounts[rowIndex]++;
                avoidsBreaks[rowIndex] = box.Style.Layout.Fragmentation.BreakInside != BreakInside.Auto;
            }

            // A line that does not fit and cannot be pushed to the next page (only the block-start padding of its box precedes it
            // in the page) is sliced, as the monolithic content: its rest, above the top of the next page, is not another line
            top += fragment.Offset.Y;
            isAfter |= fragment is BoxFragment { Box.Element.Id: "after" };
            if (fragment is TextFragment text && top >= -PagedInlineSizeTolerance)
            {
                if (isAfter)
                {
                    afterStart ??= (index, top);
                }
                else if (index > contentEnd.Page || top + fragment.Size.Height > contentEnd.Bottom)
                {
                    contentEnd = (index, top + fragment.Size.Height);
                }

                laidOutWords += text.Run.Data[text.Start..text.End].Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
            }

            foreach (var child in fragment.ChildrenSpan)
            {
                Visit(child, index, top, isAfter);
            }
        }
    }

    /// <summary>The seeds: the scenarios of the unit tests (rows of 100px on a first page of 200x300 then pages of 400x300, a paragraph in a column flex container, an automatic grid, a flex container that wraps).</summary>
    private static IEnumerable<(string Name, byte[] Data)> GetPagedInlineSizeSeeds()
    {
        byte[][] scenarios =
        [
            // Tables, a column flex container, a grid: 5 rows of 100px
            [35, 75, 55, 0, 4, 0, 100, 0, 100, 0, 100, 0, 100, 0, 100],
            [35, 75, 55, 1, 3, 1, 100, 1, 100, 1, 100, 1, 100],
            [35, 75, 55, 2, 4, 0, 100, 0, 100, 0, 100, 0, 100, 0, 100],
            [35, 75, 55, 3, 9, 0, 100, 0, 100, 0, 100, 0, 100, 0, 100, 0, 100, 0, 100, 0, 100, 0, 100, 0, 100],

            // A paragraph broken in a column flex container, in a block
            [35, 75, 55, 2, 1, 0, 100, 2, 0, 39],
            [35, 75, 55, 6, 0, 2, 0, 39],

            // A grid whose columns depend on its inline size keeps its layout
            [35, 75, 55, 4, 7, 0, 100, 0, 100, 0, 100, 0, 100, 0, 100, 0, 100, 0, 100, 0, 100],

            // A row flex container that wraps, broken between its flex lines (the items after the break start a new flex line),
            // with paragraphs, and broken inside a flex line (it keeps its layout)
            [35, 75, 55, 5, 7, 0, 100, 0, 100, 0, 100, 0, 100, 0, 100, 0, 100, 0, 100, 0, 100],
            [35, 75, 55, 5, 7, 2, 0, 20, 0, 100, 2, 0, 39, 0, 100, 0, 100, 3, 0, 10, 0, 100, 0, 100],
            [35, 75, 55, 5, 3, 0, 199, 0, 199, 0, 199, 0, 100],

            // A row flex container that wraps broken inside a flex line, and a grid whose columns depend on its inline size, followed
            // by a paragraph: the rest of the container keeps its layout, the paragraph is laid out in the next pages
            [35, 75, 55, 5, 3, 0, 199, 0, 199, 0, 199, 0, 100, 20],
            [35, 75, 55, 4, 7, 0, 100, 0, 100, 0, 100, 0, 100, 0, 100, 0, 100, 0, 100, 0, 100, 20],

            // A row that avoids breaks and does not fit below a header that is not repeated starts the next page
            [55, 55, 8, 7, 1, 3, 0, 28, 2, 0, 2],

            // Rows broken between the lines of the paragraphs of their items, side by side (pages of 100px): a grid row, the
            // cells of a table row, the items of a single-line flex container, one of them ending before the break
            [35, 75, 15, 3, 1, 2, 0, 39, 2, 0, 30],
            [35, 75, 15, 8, 2, 2, 0, 39, 2, 0, 30, 2, 0, 12],
            [35, 75, 15, 9, 2, 2, 0, 39, 2, 0, 30, 2, 0, 12],
        ];

        for (var i = 0; i < scenarios.Length; i++)
        {
            yield return ("paged-inline-size-" + i.ToString(CultureInfo.InvariantCulture), scenarios[i]);
        }
    }

    /// <summary>
    /// The seeds of the target of the aligned rows: the scenarios of the unit tests (pages of 100px whose first one is 200px wide and the next ones 400px wide, rows broken between the lines
    /// of the paragraphs of their items, an item aligned in the row, a cell that spans the next row).
    /// </summary>
    private static IEnumerable<(string Name, byte[] Data)> GetPagedInlineSizeRowSeeds()
    {
        byte[][] scenarios =
        [
            // A flex row and a grid row whose second item is aligned in the row, a flex line whose third item is aligned in it
            [35, 75, 15, 0, 1, 2, 0, 39, 2, 0, 30],
            [35, 75, 15, 1, 1, 2, 0, 39, 2, 0, 30],
            [35, 75, 15, 2, 2, 2, 0, 39, 2, 0, 30, 2, 0, 20],

            // A grid whose columns depend on its inline size, whose items are centered in their rows
            [35, 75, 15, 3, 6, 0, 100, 2, 0, 39, 0, 100, 0, 100, 2, 0, 20, 0, 100, 0, 100],

            // The cells of a table that span two rows
            [35, 75, 15, 4, 2, 2, 0, 39, 2, 0, 39, 2, 0, 4],

            // An item aligned after the break
            [35, 75, 15, 1, 1, 2, 0, 39, 0, 100],
        ];

        for (var i = 0; i < scenarios.Length; i++)
        {
            yield return ("paged-inline-size-rows-" + i.ToString(CultureInfo.InvariantCulture), scenarios[i]);
        }
    }

    /// <summary>
    /// The seeds of the target of the rows whose layout depends on the inline size: the scenarios of the unit tests (pages of 100px
    /// whose first one is 200px wide and the next ones 400px wide, rows broken between the lines of the paragraphs of their items).
    /// </summary>
    private static IEnumerable<(string Name, byte[] Data)> GetPagedInlineSizeReflowedRowSeeds()
    {
        byte[][] scenarios =
        [
            // A flex line whose items shrink, an item of an automatic grid that spans the next row, an item in a definite column, a
            // subgrid of two rows
            [75, 35, 15, 0, 3, 2, 0, 39, 2, 0, 39, 2, 0, 30, 2, 0, 20],
            [35, 75, 15, 1, 3, 2, 0, 39, 2, 0, 39, 2, 0, 30, 2, 0, 4],
            [35, 75, 15, 2, 7, 0, 100, 0, 100, 0, 100, 0, 100, 0, 100, 0, 100, 0, 100, 0, 100],
            [35, 75, 15, 3, 3, 2, 0, 39, 2, 0, 39, 2, 0, 30, 2, 0, 4],

            // An automatic grid with an item in a definite column, followed by a paragraph (pages of 300px)
            [35, 75, 55, 2, 7, 0, 100, 0, 100, 0, 100, 0, 100, 0, 100, 0, 100, 0, 100, 0, 100, 20],

            // A dense automatic grid with a header and items that span two columns, a grid whose items have rows of their own
            [35, 75, 15, 4, 9, 0, 100, 0, 100, 0, 100, 0, 100, 0, 100, 0, 100, 0, 100, 0, 100, 0, 100, 0, 100],
            [75, 35, 15, 5, 3, 2, 0, 39, 2, 0, 39, 2, 0, 30, 2, 0, 20],

            // Rows whose items have a row of their own beside their paragraph (a grid, a table row, a flex line)
            [75, 35, 15, 6, 3, 2, 0, 39, 2, 0, 39, 2, 0, 30, 2, 0, 20],
            [35, 75, 15, 7, 3, 2, 0, 39, 2, 0, 39, 2, 0, 30, 2, 0, 20],
        ];

        for (var i = 0; i < scenarios.Length; i++)
        {
            yield return ("paged-inline-size-reflowed-rows-" + i.ToString(CultureInfo.InvariantCulture), scenarios[i]);
        }
    }

    /// <summary>
    /// The seeds of the target of the multi-column containers: the scenarios of the unit tests (rows of 100px that avoid breaks,
    /// a paragraph, on a first page of 200x300 then pages of 400x300) in each container.
    /// </summary>
    private static IEnumerable<(string Name, byte[] Data)> GetPagedInlineSizeColumnSeeds()
    {
        for (var i = 0; i < PagedInlineSizeColumnContainers.Length; i++)
        {
            var container = (byte)i;
            yield return ("paged-inline-size-columns-rows-" + i.ToString(CultureInfo.InvariantCulture), new byte[] { 35, 75, 55, container, 9, 1, 100, 1, 100, 1, 100, 1, 100, 1, 100, 1, 100, 1, 100, 1, 100, 1, 100, 1, 100 });
            yield return ("paged-inline-size-columns-paragraph-" + i.ToString(CultureInfo.InvariantCulture), new byte[] { 35, 75, 55, container, 2, 2, 0, 39, 0, 50, 2, 0, 39 });

            // (followed by a paragraph)
            yield return ("paged-inline-size-columns-after-" + i.ToString(CultureInfo.InvariantCulture), new byte[] { 35, 75, 55, container, 9, 1, 100, 1, 100, 1, 100, 1, 100, 1, 100, 1, 100, 1, 100, 1, 100, 1, 100, 1, 100, 20 });
        }

        // (pages of 200px, 300px and 400px: a page of 400x300 then pages of 300x300, rows of 100px and a paragraph)
        yield return ("paged-inline-size-columns-several-sizes", [75, 55, 55, 0, 11, 1, 100, 1, 100, 1, 100, 1, 100, 2, 0, 39, 1, 100, 1, 100, 1, 100, 1, 100, 2, 0, 39, 1, 100, 1, 100]);

        // (a first page of 200x300 then pages of 400x300: two rows with a paragraph of 39 words in the container nested in their item)
        for (var i = 0; i < PagedInlineSizeColumnContainers.Length; i++)
        {
            if (PagedInlineSizeColumnContainers[i].Start == PagedInlineSizeNestedItemsStart)
            {
                yield return ("paged-inline-size-columns-nested-items-" + i.ToString(CultureInfo.InvariantCulture), [35, 75, 55, (byte)i, 1, 2, 0, 39, 2, 0, 39, 39]);
            }
        }

        // (pages of 400x300: five rows with a paragraph of 8 words that starts lower than its row, then a paragraph)
        for (var i = 0; i < PagedInlineSizeColumnContainers.Length; i++)
        {
            if (PagedInlineSizeColumnContainers[i].Row.Contains("line-height: 3; {1}", StringComparison.Ordinal))
            {
                yield return ("paged-inline-size-columns-balanced-rows-" + i.ToString(CultureInfo.InvariantCulture), [75, 75, 55, (byte)i, 4, 2, 0, 8, 2, 0, 8, 2, 0, 8, 2, 0, 8, 2, 0, 8, 1]);
            }
        }

        // (pages of 400x300: a multi-column container nested in another one, after a block, with 12 rows of 50px that avoid breaks)
        var nested = (byte)Array.FindIndex(PagedInlineSizeColumnContainers, container => container.Start.EndsWith("<div style='height: 40px'></div><div style='columns: 2; column-gap: 0'>", StringComparison.Ordinal));
        yield return ("paged-inline-size-columns-nested", [75, 75, 55, nested, 11, 1, 50, 1, 50, 1, 50, 1, 50, 1, 50, 1, 50, 1, 50, 1, 50, 1, 50, 1, 50, 1, 50, 1, 50]);
    }

    /// <summary>
    /// Decodes the input to a document whose first page has another inline size than the next ones, with monolithic content
    /// that the breaks may slice (a box with size containment of a fixed or percentage width, centered or not, an SVG image, an
    /// inline-block in a paragraph, between words; a box with size containment or an inline-block in a line box, followed by a
    /// word or not, beside a paragraph in a grid row, a flex row, a table row)
    /// between paragraphs, and checks its pages: each item is in a page, the first pages of the items follow their order, each
    /// word is laid out once, and the parts of a sliced item continue each other (the same size, and the same inline position
    /// out of a row, from the end of the previous page).
    /// </summary>
    [FuzzTarget("webplatform-paged-inline-size-sliced")]
    [FuzzSeedSource(nameof(GetPagedInlineSizeSlicedSeeds))]
    [FuzzDictionary(nameof(PagedInlineSizeTokens))]
    public static void PagedInlineSizeSliced(ReadOnlySpan<byte> data)
    {
        var position = 0;
        byte Next(ReadOnlySpan<byte> input) => position < input.Length ? input[position++] : (byte)0;

        var firstWidth = ((Next(data) % 100) + 5) * 5;
        var width = ((Next(data) % 100) + 5) * 5;
        var height = ((Next(data) % 100) + 5) * 5;
        var itemCount = (Next(data) % PagedInlineSizeMaxRows) + 1;
        var markup = new StringBuilder(string.Create(CultureInfo.InvariantCulture, $"<!DOCTYPE html><style>body {{ margin: 0; font: 10px/1 Ahem }} @page {{ size: {width}px {height}px; margin: 0 }} @page :first {{ size: {firstWidth}px {height}px }}</style>"));
        var words = 0;
        var isMonolithic = new bool[itemCount];
        var isInRow = new bool[itemCount];
        for (var i = 0; i < itemCount; i++)
        {
            var kind = Next(data);
            var size = Next(data);
            var extent = Next(data) * 3;
            var id = "r" + i.ToString(CultureInfo.InvariantCulture);
            var wordCount = Next(data) % 20;
            var text = string.Join(' ', Enumerable.Repeat("XXXX", wordCount));
            words += wordCount;
            isMonolithic[i] = (kind % 8) != 0;
            isInRow[i] = (kind % 8) >= 5;

            // (in a row: a box with size containment, or an inline-block in a line box, followed by a word or not)
            var lineWord = (kind & 48) == 48 && (kind % 8) >= 5;
            words += lineWord ? 1 : 0;
            var monolithic = (kind & 32) != 0
                ? string.Create(CultureInfo.InvariantCulture, $"<div style='{((kind % 8) == 6 ? "flex: none" : "")}'><span id={id} style='display: inline-block; width: {size}px; height: {extent}px; vertical-align: top'></span>{(lineWord ? " XXXX" : "")}</div>")
                : string.Create(CultureInfo.InvariantCulture, $"<div id={id} style='{((kind % 8) == 6 ? "flex: none; " : "")}contain: size; width: {size}px; height: {extent}px'></div>");
            markup.Append((kind % 8) switch
            {
                0 => string.Create(CultureInfo.InvariantCulture, $"<p id={id} style='margin: {size % 30}px 0'>{text}</p>"),
                1 => string.Create(CultureInfo.InvariantCulture, $"<div id={id} style='contain: size; width: {size}px; height: {extent}px{((kind & 8) != 0 ? "; margin: 0 auto" : "")}'></div><p style='margin: 0'>{text}</p>"),
                2 => string.Create(CultureInfo.InvariantCulture, $"<div id={id} style='contain: size; width: {size % 101}%; height: {extent}px'></div><p style='margin: 0'>{text}</p>"),
                3 => string.Create(CultureInfo.InvariantCulture, $"<svg id={id} width={size} height={extent} style='display: block'></svg><p style='margin: 0'>{text}</p>"),
                4 => string.Create(CultureInfo.InvariantCulture, $"<p style='margin: 0{((kind & 8) != 0 ? "; text-align: center" : "")}'>{((kind & 16) != 0 ? text : "")}<span id={id} style='display: inline-block; width: {size}px; height: {extent}px; vertical-align: top'></span>{((kind & 16) != 0 ? "" : text)}</p>"),
                5 => string.Create(CultureInfo.InvariantCulture, $"<div style='display: grid; grid-template-columns: 1fr 1fr; align-items: start'><div>{text}</div>{monolithic}</div>"),
                6 => string.Create(CultureInfo.InvariantCulture, $"<div style='display: flex; align-items: flex-start'><div style='flex: 1 1 0; min-width: 0'>{text}</div>{monolithic}</div>"),
                _ => string.Create(CultureInfo.InvariantCulture, $"<table style='width: 100%; border-spacing: 0'><tr><td style='padding: 0'>{text}</td><td style='padding: {size % 30}px 0 0'>{monolithic}</td></tr></table>"),
            });
        }

        using var context = new BrowsingContext();
        var document = context.Navigate("https://example.com/", _ => markup.ToString());
        context.EventLoop.RunUntilIdle();
        using var session = document.BeginPrint(new PrintOptions { PageWidth = width, PageHeight = height });
        var pages = session.GetPages();
        FuzzAssert.True(pages.Count > 0, "the document has a page");

        // The fragments of the items by page (their rectangles in the page), and the words of the text fragments that start in their
        // page (the part of a sliced line after the end of the page is in the next page)
        var fragments = new List<(int Page, double X, double Y, double Width, double Height)>[itemCount];
        var laidOutWords = 0;
        foreach (var page in pages)
        {
            Visit(page.Content, page.Index, x: 0, y: 0);
        }

        var previous = 0;
        for (var i = 0; i < itemCount; i++)
        {
            FuzzAssert.True(fragments[i] is { Count: > 0 }, string.Create(CultureInfo.InvariantCulture, $"the item {i} is in a page: {markup}"));
            FuzzAssert.True(fragments[i][0].Page >= previous, string.Create(CultureInfo.InvariantCulture, $"the item {i} starts in a page after the one of the previous item: {markup}"));
            previous = fragments[i][0].Page;
            if (!isMonolithic[i])
                continue;

            // (the part of a sliced item in a page continues the part in the previous page; an item without block size is not
            // sliced, it may be at the end of a page and at the start of the next one)
            for (var j = 1; j < fragments[i].Count && fragments[i][0].Height > PagedInlineSizeTolerance; j++)
            {
                var (page, x, y, fragmentWidth, fragmentHeight) = fragments[i][j];
                var before = fragments[i][j - 1];
                FuzzAssert.True(page == before.Page + 1 && (isInRow[i] || Math.Abs(x - before.X) <= PagedInlineSizeTolerance) && Math.Abs(fragmentWidth - before.Width) <= PagedInlineSizeTolerance
                    && Math.Abs(fragmentHeight - before.Height) <= PagedInlineSizeTolerance && Math.Abs(y - (before.Y - height)) <= PagedInlineSizeTolerance,
                    string.Create(CultureInfo.InvariantCulture, $"the part of the item {i} in the page {page} ({x}, {y}, {fragmentWidth}x{fragmentHeight}) continues the part in the previous page ({before.X}, {before.Y}, {before.Width}x{before.Height}): {markup}"));
            }
        }

        FuzzAssert.Equal(words, laidOutWords, $"the number of words laid out in the pages: {markup}");

        void Visit(Fragment fragment, int index, double x, double y)
        {
            FuzzAssert.True(double.IsFinite(fragment.Offset.X) && double.IsFinite(fragment.Offset.Y) && double.IsFinite(fragment.Size.Width) && double.IsFinite(fragment.Size.Height), "the rectangle of a fragment is finite");
            x += fragment.Offset.X;
            y += fragment.Offset.Y;
            if (fragment is BoxFragment { Box: { Element: { } element, PseudoElement: null } } && element.Id is ['r', .. var number] && int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var itemIndex) && itemIndex < itemCount)
            {
                (fragments[itemIndex] ??= []).Add((index, x, y, fragment.Size.Width, fragment.Size.Height));
            }

            if (fragment is TextFragment text && y >= -PagedInlineSizeTolerance && y < height - PagedInlineSizeTolerance)
            {
                laidOutWords += text.Run.Data[text.Start..text.End].Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
            }

            foreach (var child in fragment.ChildrenSpan)
            {
                Visit(child, index, x, y);
            }
        }
    }

    /// <summary>
    /// The seeds of the target of the sliced content: the scenarios of the unit tests (pages of 300px whose first one is 200px
    /// wide and the next ones 400px wide, content of 400px or 700px that the break slices, followed by a paragraph or beside one
    /// in a row).
    /// </summary>
    private static IEnumerable<(string Name, byte[] Data)> GetPagedInlineSizeSlicedSeeds()
    {
        byte[][] scenarios =
        [
            // A box with size containment, 150px wide (400px tall, 699px tall), 50% wide, centered; an SVG image
            [35, 75, 55, 0, 1, 150, 133, 4],
            [35, 75, 55, 0, 1, 150, 233, 4],
            [35, 75, 55, 0, 2, 50, 133, 4],
            [35, 75, 55, 0, 9, 150, 133, 4],
            [35, 75, 55, 0, 3, 150, 133, 4],

            // An inline-block alone in its line box, centered, followed and preceded by words
            [35, 75, 55, 0, 4, 150, 133, 0],
            [35, 75, 55, 0, 12, 150, 133, 0],
            [35, 75, 55, 0, 4, 170, 133, 2],
            [35, 75, 55, 0, 20, 150, 133, 2],

            // A monolithic item beside a paragraph in a grid row, a flex row, a table row; an inline-block in a line box there,
            // followed by a word in the grid row
            [35, 75, 55, 0, 5, 80, 133, 19],
            [35, 75, 55, 0, 6, 80, 133, 19],
            [35, 75, 55, 0, 7, 80, 133, 19],
            [35, 75, 55, 0, 37, 80, 133, 19],
            [35, 75, 55, 0, 38, 80, 133, 19],
            [35, 75, 55, 0, 39, 80, 133, 19],
            [35, 75, 55, 0, 53, 80, 133, 19],

            // Paragraphs around a sliced box
            [35, 75, 55, 2, 0, 0, 0, 19, 1, 150, 133, 19, 0, 10, 0, 19],
        ];

        for (var i = 0; i < scenarios.Length; i++)
        {
            yield return ("paged-inline-size-sliced-" + i.ToString(CultureInfo.InvariantCulture), scenarios[i]);
        }
    }

    /// <summary>The tokens of the target: a row of 100px, a row that avoids breaks, a row with a paragraph.</summary>
    private static string[] PagedInlineSizeTokens => ["\u0000d", "\u0001d", "\u0002\u0000'"];
}
