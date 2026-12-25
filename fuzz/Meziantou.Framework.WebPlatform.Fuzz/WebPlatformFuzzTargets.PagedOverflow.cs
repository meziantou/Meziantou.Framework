using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the content that overflows a box of a definite block size across a break to a page of another inline size: the
/// input is decoded to the sizes of the first page and of the next ones, to a paragraph, to a container (a block, a flex item, two
/// flex items side by side, an item of a column flex container, a grid item, a table cell, the columns of a multi-column
/// container), and to its blocks (paragraphs, boxes of a definite block size, which may be 0, whose lines may overflow them, that
/// contain a box of a definite block size or not, floats). Each line is printed exactly once, in the page area: the content that
/// overflows a box continues in the next pages, and the blocks after the box that end in the first one are not printed again.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int PagedOverflowMaxBlocks = 5;

    /// <summary>The opening markup of the containers, the markup between the blocks of their two items, or null, and their closing markup.</summary>
    private static readonly (string Start, string? Next, string End)[] PagedOverflowContainers =
    [
        ("<div>", null, "</div>"),
        ("<div style='display: flex'><div>", null, "</div></div>"),
        ("<div style='display: flex'><div style='flex: 1 1 0; min-width: 0'>", "</div><div style='flex: 1 1 0; min-width: 0'>", "</div></div>"),
        ("<div style='display: flex; flex-direction: column'><div>", "</div><div>", "</div></div>"),
        ("<div style='display: grid'><div>", "</div><div>", "</div></div>"),
        ("<table style='border-spacing: 0; width: 100%'><tr><td style='padding: 0; vertical-align: top'>", "</td><td style='padding: 0; vertical-align: top'>", "</td></tr></table>"),
        ("<div style='columns: 2; column-gap: 0'>", null, "</div>"),
    ];

    [FuzzTarget("webplatform-paged-overflow")]
    [FuzzSeedSource(nameof(GetPagedOverflowSeeds))]
    [FuzzDictionary(nameof(PagedOverflowTokens))]
    internal static void PagedOverflow(ReadOnlySpan<byte> data)
    {
        var position = 0;
        byte Next(ReadOnlySpan<byte> input) => position < input.Length ? input[position++] : (byte)0;

        // (the lines have at most 5 characters, and the columns and the items at least 100px)
        var firstWidth = 200 + (Next(data) % 5 * 50);
        var width = 200 + (Next(data) % 5 * 50);
        var height = 50 + (Next(data) % 20 * 10);
        var (start, next, end) = PagedOverflowContainers[Next(data) % PagedOverflowContainers.Length];
        var expected = new HashSet<string>(StringComparer.Ordinal);
        var markup = new StringBuilder(string.Create(CultureInfo.InvariantCulture, $"<!DOCTYPE html><style>body {{ margin: 0; font: 10px/1 Ahem; orphans: 1; widows: 1 }} p {{ margin: 0 }} @page {{ size: {width}px {height}px; margin: 0 }} @page :first {{ size: {firstWidth}px {height}px }}</style>"));
        AppendParagraph(Next(data) % 24);
        markup.Append(start);
        var blockCount = (Next(data) % PagedOverflowMaxBlocks) + 1;
        for (var i = 0; i < blockCount; i++)
        {
            var flags = Next(data);
            var size = Next(data);
            var lineCount = (Next(data) % 40) + 1;
            if ((flags & 0x80) != 0 && next is not null)
            {
                markup.Append(next);
                next = null;
            }

            switch (flags & 3)
            {
                case 0:
                    AppendParagraph(lineCount);
                    break;

                case 1:
                    markup.Append(CultureInfo.InvariantCulture, $"<div style='float: {((flags & 4) != 0 ? "left" : "right")}; width: 50px'>");
                    AppendLines(lineCount);
                    markup.Append("</div>");
                    break;

                default:
                    markup.Append(CultureInfo.InvariantCulture, $"<div style='height: {((flags & 32) != 0 ? 0 : ((size % 16) + 1) * 10)}px'>");
                    if ((flags & 8) != 0)
                    {
                        AppendParagraph((size >> 4) + 1);
                    }

                    if ((flags & 16) != 0)
                    {
                        markup.Append(CultureInfo.InvariantCulture, $"<div style='height: {((flags & 64) != 0 ? 0 : ((size >> 4) + 1) * 10)}px'>");
                    }

                    AppendParagraph(lineCount);
                    markup.Append((flags & 16) != 0 ? "</div></div>" : "</div>");
                    break;
            }
        }

        markup.Append(end);
        AppendParagraph(Next(data) % 24);

        using var context = new BrowsingContext();
        var document = context.Navigate("https://example.com/", _ => markup.ToString());
        context.EventLoop.RunUntilIdle();
        using var session = document.BeginPrint(new PrintOptions { PageWidth = width, PageHeight = height });
        var printed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var page in session.GetPages())
        {
            Visit(page.Content, top: 0);
        }

        FuzzAssert.Equal(expected.Count, printed.Count, $"the number of lines printed: {markup}");

        void AppendParagraph(int count)
        {
            if (count > 0)
            {
                markup.Append("<p>");
                AppendLines(count);
                markup.Append("</p>");
            }
        }

        void AppendLines(int count)
        {
            for (var line = 0; line < count; line++)
            {
                var text = "L" + expected.Count.ToString(CultureInfo.InvariantCulture);
                expected.Add(text);
                markup.Append(line > 0 ? "<br>" : "").Append(text);
            }
        }

        void Visit(Fragment fragment, double top)
        {
            // (the lines and the block sizes are multiples of 10px, as the pages: the breaks slice no line)
            top += fragment.Offset.Y;
            if (fragment is TextFragment text && text.Run.Data[text.Start..text.End].Trim() is { Length: > 0 } line)
            {
                FuzzAssert.True(top >= -PagedInlineSizeTolerance && top + fragment.Size.Height <= height + PagedInlineSizeTolerance, $"the line {line} is at {top} in a page of {height}: {markup}");
                FuzzAssert.True(printed.Add(line), $"the line {line} is printed twice: {markup}");
            }

            foreach (var child in fragment.ChildrenSpan)
            {
                Visit(child, top);
            }
        }
    }

    /// <summary>
    /// The seeds: the scenarios of the unit tests, in each container: lines that overflow a box, before another paragraph, before a
    /// float; a box that contains a box of a definite block size, after a paragraph; a box without block size, also at the end of a
    /// page; a box after two floats.
    /// </summary>
    private static IEnumerable<(string Name, byte[] Data)> GetPagedOverflowSeeds()
    {
        for (byte container = 0; container < 7; container++)
        {
            var name = "paged-overflow-" + container.ToString(CultureInfo.InvariantCulture);
            yield return (name + "-paragraph", [0, 4, 0, container, 0, 1, 2, 1, 30, 0, 0, 0]);
            yield return (name + "-float", [0, 4, 0, container, 0, 1, 2, 1, 30, 1, 0, 1]);
            yield return (name + "-nested", [0, 4, 0, container, 3, 0, 0x1A, 0x22, 30]);
            yield return (name + "-short", [4, 0, 0, container, 1, 1, 2, 0, 30, 0, 0, 1, 3]);
            yield return (name + "-empty", [0, 4, 0, container, 2, 0, 0x22, 0, 30]);
            yield return (name + "-empty-page-end", [0, 4, 0, container, 5, 1, 0, 0, 0, 0xEA, 0, 30]);
            yield return (name + "-empty-nested", [4, 0, 0, container, 2, 1, 0x72, 0, 7, 0, 0, 1, 3]);
            yield return (name + "-two-floats", [0, 4, 0, container, 1, 3, 5, 0, 11, 1, 0, 9, 2, 0, 0, 0, 0, 1]);
            yield return (name + "-items", [0, 4, 5, container, 2, 3, 2, 2, 39, 0, 0, 0, 0x82, 4, 30, 0, 0, 2, 5]);
        }
    }

    private static byte[][] PagedOverflowTokens => FuzzDictionary.Binary("\u0002\u0002\u001E", "\u0001\u0000\u0001", "\u001A\u0022\u001E", "\u0082\u0004\u001E", "\u0022\u0000\u001E", "\u00A2\u0000\u001E", "\u0000\u0000\u0000");
}
