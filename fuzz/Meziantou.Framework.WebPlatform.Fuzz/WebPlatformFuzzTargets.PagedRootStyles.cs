using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the styles of the root and of the body in the pages (the styles of the application stylesheets:
/// <c>html, body { height: 100% }</c>, <c>min-height: 100vh</c>, a flex body) with page rules whose page areas have other
/// widths (<c>@page :first</c>, <c>:left</c> and <c>:right</c>). The input is decoded to the size and the margins of the
/// pages, the page rules, a style of the root, and paragraphs of words: each word is an empty inline-block of the same width,
/// without spaces between them, so each line of a paragraph holds as many words as fit in the width of the page area of its
/// page. Each word is laid out once, in the order of the document, the lines are filled in the width of their own page area,
/// and the styles that do not change the layout of a content taller than the root (a fixed or minimum height of the root or
/// of the body) put each word at the place it has without them
/// (https://github.com/meziantou/Meziantou.Framework/issues/6565).
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int PagedRootStylesMaxParagraphs = 8;
    private const int PagedRootStylesMaxWords = 60;
    private const double PagedRootStylesBodyInlineMargin = 8;
    private const double PagedRootStylesTolerance = 0.01;

    /// <summary>The styles of the root and of the body, and whether the content keeps the place it has without them.</summary>
    private static readonly (string Style, bool KeepsLayout)[] PagedRootStylesValues =
    [
        ("", true),
        ("html { height: 100% }", true),
        ("html, body { height: 100% }", true),
        ("html { min-height: 100% }", true),
        ("body { min-height: 100vh }", true),
        ("html { height: 100vh }", true),
        ("body { height: 100vh }", true),
        ("html, body { min-height: 100% }", true),
        ("body { display: flex; flex-direction: column; min-height: 100vh }", false),
        ("html { display: flex; flex-direction: column } body { flex: 1 }", false),
        ("html { height: 100% } body { display: flex; flex-direction: column; height: 100% }", false),
    ];

    /// <summary>Decodes the input to a document whose root has a style of an application stylesheet, and checks the lines of its pages.</summary>
    [FuzzTarget("webplatform-paged-root-styles")]
    [FuzzSeedSource(nameof(GetPagedRootStylesSeeds))]
    public static void PagedRootStyles(ReadOnlySpan<byte> data)
    {
        var position = 0;
        byte Next(ReadOnlySpan<byte> input) => position < input.Length ? input[position++] : (byte)0;

        // (the page areas are at least 70px wide, and the words at most 54px: a word fits in a line)
        var width = 150 + Next(data);
        var height = 100 + Next(data);
        var marginTop = Next(data) % 31;
        var marginRight = Next(data) % 41;
        var marginBottom = Next(data) % 31;
        var marginLeft = Next(data) % 41;
        var pageRules = new StringBuilder(string.Create(CultureInfo.InvariantCulture, $"@page {{ size: {width}px {height}px; margin: {marginTop}px {marginRight}px {marginBottom}px {marginLeft}px }}"));
        var first = Next(data);
        var firstMargin = Next(data) % 41;
        pageRules.Append((first % 4) switch
        {
            1 => " @page :first { margin: 0 }",
            2 => string.Create(CultureInfo.InvariantCulture, $" @page :first {{ size: {150 + firstMargin * 6}px {height}px }}"),
            3 => string.Create(CultureInfo.InvariantCulture, $" @page :first {{ margin-left: {firstMargin}px; margin-right: {40 - firstMargin}px }}"),
            _ => "",
        });
        var sides = Next(data);
        var sideMargin = Next(data) % 41;
        pageRules.Append((sides % 3) switch
        {
            1 => string.Create(CultureInfo.InvariantCulture, $" @page :left {{ margin-left: {sideMargin}px; margin-right: 0 }}"),
            2 => string.Create(CultureInfo.InvariantCulture, $" @page :right {{ margin-right: {sideMargin}px }}"),
            _ => "",
        });

        var (rootStyle, keepsLayout) = PagedRootStylesValues[Next(data) % PagedRootStylesValues.Length];
        var wordWidth = 5 + (Next(data) % 50);
        var paragraphCount = (Next(data) % PagedRootStylesMaxParagraphs) + 1;
        var content = new StringBuilder();
        var paragraphs = new List<int>();
        for (var i = 0; i < paragraphCount; i++)
        {
            var flags = Next(data);
            var wordCount = Next(data) % (PagedRootStylesMaxWords + 1);
            var depth = flags % 3;
            content.Append(string.Concat(Enumerable.Repeat("<div>", depth)));
            content.Append((flags & 4) != 0 ? "<p style='break-before: page'>" : "<p>");
            for (var j = 0; j < wordCount; j++)
            {
                content.Append(CultureInfo.InvariantCulture, $"<i id=w{paragraphs.Count}></i>");
                paragraphs.Add(i);
            }

            content.Append("</p>");
            content.Append(string.Concat(Enumerable.Repeat("</div>", depth)));
        }

        var markup = CreatePagedRootStylesMarkup(pageRules.ToString(), rootStyle, wordWidth, content.ToString());
        var words = GetPagedRootStylesWords(markup, width, height, paragraphs.Count, out var pageWidths);

        // Each word is laid out once, in the order of the document
        for (var i = 0; i < words.Length; i++)
        {
            FuzzAssert.True(words[i].Count == 1, string.Create(CultureInfo.InvariantCulture, $"the word {i} is laid out {words[i].Count} times: {markup}"));
            FuzzAssert.True(i == 0 || Compare(words[i - 1], words[i]) < 0, string.Create(CultureInfo.InvariantCulture, $"the word {i} is before the previous one: {markup}"));
        }

        // The lines are filled in the width of the page area of their page: each line but the last one of its paragraph has as
        // many words as fit in it, and the words are side by side from the start of the line
        for (var i = 0; i < words.Length;)
        {
            var (page, _, y, _) = words[i];
            var end = i + 1;
            while (end < words.Length && paragraphs[end] == paragraphs[i] && words[end].Page == page && Math.Abs(words[end].Y - y) <= PagedRootStylesTolerance)
            {
                end++;
            }

            var available = pageWidths[page] - (2 * PagedRootStylesBodyInlineMargin);
            var capacity = Math.Max(1, (int)Math.Floor((available + PagedRootStylesTolerance) / wordWidth));
            var isLastLine = end == words.Length || paragraphs[end] != paragraphs[i];
            FuzzAssert.True(end - i <= capacity && (isLastLine || end - i == capacity),
                string.Create(CultureInfo.InvariantCulture, $"the line of the word {i} in the page {page} has {end - i} words instead of {capacity} (a page area of {pageWidths[page]}px): {markup}"));
            for (var j = i; j < end; j++)
            {
                var x = PagedRootStylesBodyInlineMargin + ((j - i) * wordWidth);
                FuzzAssert.True(Math.Abs(words[j].X - x) <= PagedRootStylesTolerance, string.Create(CultureInfo.InvariantCulture, $"the word {j} in the page {page} is at x = {words[j].X}px instead of {x}px: {markup}"));
            }

            i = end;
        }

        // A fixed or minimum height of the root or of the body does not move a content that overflows them
        if (keepsLayout && rootStyle.Length > 0)
        {
            var expectedMarkup = CreatePagedRootStylesMarkup(pageRules.ToString(), rootStyle: "", wordWidth, content.ToString());
            var expected = GetPagedRootStylesWords(expectedMarkup, width, height, paragraphs.Count, out _);
            for (var i = 0; i < words.Length; i++)
            {
                FuzzAssert.True(words[i].Page == expected[i].Page && Math.Abs(words[i].X - expected[i].X) <= PagedRootStylesTolerance && Math.Abs(words[i].Y - expected[i].Y) <= PagedRootStylesTolerance,
                    string.Create(CultureInfo.InvariantCulture, $"with '{rootStyle}', the word {i} is in the page {words[i].Page} at ({words[i].X}, {words[i].Y}) instead of the page {expected[i].Page} at ({expected[i].X}, {expected[i].Y}): {markup}"));
            }
        }

        static int Compare((int Page, double X, double Y, int Count) a, (int Page, double X, double Y, int Count) b)
        {
            if (a.Page != b.Page)
                return a.Page.CompareTo(b.Page);

            if (Math.Abs(a.Y - b.Y) > PagedRootStylesTolerance)
                return a.Y.CompareTo(b.Y);

            return Math.Abs(a.X - b.X) > PagedRootStylesTolerance ? a.X.CompareTo(b.X) : 0;
        }
    }

    private static string CreatePagedRootStylesMarkup(string pageRules, string rootStyle, int wordWidth, string content)
    {
        return string.Create(CultureInfo.InvariantCulture, $$"""
            <!DOCTYPE html><style>
            {{pageRules}}
            body { margin: 8px {{PagedRootStylesBodyInlineMargin}}px; font: 10px/1 Ahem }
            p { margin: 0 0 10px }
            i { display: inline-block; vertical-align: top; width: {{wordWidth}}px; height: 10px }
            {{rootStyle}}
            </style>{{content}}
            """);
    }

    /// <summary>Lays out the pages of the document, and returns the page and the position of the first fragment of each word, and its number of fragments.</summary>
    private static (int Page, double X, double Y, int Count)[] GetPagedRootStylesWords(string markup, int width, int height, int wordCount, out double[] pageWidths)
    {
        using var context = new BrowsingContext();
        var document = context.Navigate("https://example.com/", _ => markup);
        context.EventLoop.RunUntilIdle();
        using var session = document.BeginPrint(new PrintOptions { PageWidth = width, PageHeight = height });
        var pages = session.GetPages();
        FuzzAssert.True(pages.Count > 0, "the document has a page");

        var words = new (int Page, double X, double Y, int Count)[wordCount];
        pageWidths = new double[pages.Count];
        foreach (var page in pages)
        {
            pageWidths[page.Index] = page.Content.Size.Width;
            Visit(page.Content, page.Index, PhysicalOffset.Zero);
        }

        return words;

        void Visit(Fragment fragment, int index, PhysicalOffset origin)
        {
            FuzzAssert.True(double.IsFinite(fragment.Offset.X) && double.IsFinite(fragment.Offset.Y) && double.IsFinite(fragment.Size.Width) && double.IsFinite(fragment.Size.Height), "the rectangle of a fragment is finite");
            var offset = origin + fragment.Offset;
            if (fragment is BoxFragment { Box: { Element.Id: ['w', .. var number], PseudoElement: null } } && int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var word) && word < wordCount)
            {
                words[word] = words[word].Count == 0 ? (index, offset.X, offset.Y, 1) : words[word] with { Count = words[word].Count + 1 };
            }

            foreach (var child in fragment.ChildrenSpan)
            {
                Visit(child, index, offset);
            }
        }
    }

    /// <summary>
    /// The seeds: the scenario of https://github.com/meziantou/Meziantou.Framework/issues/6565 (a first page without margins
    /// and a root as tall as the page area) with the styles of the root, and pages whose left and right pages have other widths.
    /// </summary>
    private static IEnumerable<(string Name, byte[] Data)> GetPagedRootStylesSeeds()
    {
        for (var style = 0; style < PagedRootStylesValues.Length; style++)
        {
            // Pages of 250x200px with margins of 30px, a first page without margins, 3 paragraphs of 40 words of 20px
            yield return ("paged-root-styles-first-" + style.ToString(CultureInfo.InvariantCulture), [100, 100, 30, 30, 30, 30, 1, 0, 0, 0, (byte)style, 15, 2, 0, 40, 1, 40, 2, 40]);
        }

        // Left and right pages of other widths, with a forced break
        yield return ("paged-root-styles-sides", [100, 100, 10, 10, 10, 10, 0, 0, 1, 40, 0, 7, 3, 0, 60, 4, 60, 0, 60]);
        yield return ("paged-root-styles-first-size", [50, 50, 0, 20, 0, 20, 2, 30, 2, 5, 1, 20, 2, 0, 60, 0, 60]);
    }
}
