using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the margins at the page breaks: the input is decoded to the block size of the pages and to blocks that fit in a
/// page and avoid breaks, nested in boxes whose margins collapse with theirs. The margins adjoining an unforced break are
/// truncated (https://drafts.csswg.org/css-break-3/#break-margins), so the page and the position of each block are known, and
/// the last page is the one of the last block.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int PagedMarginsMaxBlocks = 12;

    /// <summary>Decodes the input to a document whose blocks have margins, and checks the position of the blocks in the pages.</summary>
    [FuzzTarget("webplatform-paged-margins")]
    [FuzzSeedSource(nameof(GetPagedMarginsSeeds))]
    public static void PagedMargins(ReadOnlySpan<byte> data)
    {
        var position = 0;
        byte Next(ReadOnlySpan<byte> input) => position < input.Length ? input[position++] : (byte)0;

        var height = 100 + Next(data);
        var blockCount = (Next(data) % PagedMarginsMaxBlocks) + 1;
        var markup = new StringBuilder("<!DOCTYPE html><style>body { margin: 0 }</style>");
        var expected = new (int Page, double Top)[blockCount];
        var page = 0;
        var end = 0;
        var previousMargin = 0;
        for (var i = 0; i < blockCount; i++)
        {
            var depth = Next(data) % 4;
            var blockSize = (Next(data) % 100) + 1;
            var marginStart = 0;
            var marginEnd = 0;
            for (var level = 0; level <= depth; level++)
            {
                // (no margin before the first block: it is not adjoining to a break)
                var start = i == 0 ? 0 : Next(data);
                var after = Next(data) * 4;
                marginStart = Math.Max(marginStart, start);
                marginEnd = Math.Max(marginEnd, after);
                var leaf = level == depth ? string.Create(CultureInfo.InvariantCulture, $" id=b{i} ") : " ";
                var leafStyle = level == depth ? string.Create(CultureInfo.InvariantCulture, $"; height: {blockSize}px; break-inside: avoid") : "";
                markup.Append(CultureInfo.InvariantCulture, $"<div{leaf}style='margin: {start}px 0 {after}px{leafStyle}'>");
            }

            for (var level = 0; level <= depth; level++)
            {
                markup.Append("</div>");
            }

            var top = end + Math.Max(previousMargin, marginStart);
            if (top + blockSize > height)
            {
                page++;
                top = 0;
            }

            expected[i] = (page, top);
            end = top + blockSize;
            previousMargin = marginEnd;
        }

        using var context = new BrowsingContext();
        var document = context.Navigate("https://example.com/", _ => markup.ToString());
        context.EventLoop.RunUntilIdle();
        if (page > 0)
        {
            using var limitedSession = document.BeginPrint(new PrintOptions { PageWidth = 200, PageHeight = height, MarginTop = 0, MarginRight = 0, MarginBottom = 0, MarginLeft = 0, MaxPages = page });
            var isRefused = false;
            try
            {
                limitedSession.GetPages();
            }
            catch (InvalidOperationException)
            {
                isRefused = true;
            }

            FuzzAssert.True(isRefused, $"the {page + 1} pages are not refused by a maximum of {page} pages of {height}px: {markup}");
        }

        using var session = document.BeginPrint(new PrintOptions { PageWidth = 200, PageHeight = height, MarginTop = 0, MarginRight = 0, MarginBottom = 0, MarginLeft = 0, MaxPages = page + 1 });
        var pages = session.GetPages();
        FuzzAssert.Equal(page + 1, pages.Count, $"the number of pages of {height}px: {markup}");

        var fragmentCounts = new int[blockCount];
        foreach (var printedPage in pages)
        {
            Visit(printedPage.Content, printedPage.Index, top: 0);
        }

        for (var i = 0; i < blockCount; i++)
        {
            FuzzAssert.Equal(1, fragmentCounts[i], $"the number of fragments of the block {i} in pages of {height}px: {markup}");
        }

        void Visit(Fragment fragment, int index, double top)
        {
            top += fragment.Offset.Y;
            if (fragment is BoxFragment { Box: { Element.Id: ['b', .. var number], PseudoElement: null } } && int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var block))
            {
                fragmentCounts[block]++;
                FuzzAssert.Equal(expected[block].Page, index, $"the page of the block {block} in pages of {height}px: {markup}");
                FuzzAssert.True(Math.Abs(expected[block].Top - top) < 0.01, string.Create(CultureInfo.InvariantCulture, $"the block {block} is at {top}px instead of {expected[block].Top}px in pages of {height}px: {markup}"));
            }

            foreach (var child in fragment.ChildrenSpan)
            {
                Visit(child, index, top);
            }
        }
    }

    /// <summary>The seeds: the scenarios of the unit tests (pages of 200px, a block of 100px then blocks whose margins are at the break).</summary>
    private static IEnumerable<(string Name, byte[] Data)> GetPagedMarginsSeeds()
    {
        byte[][] scenarios =
        [
            // The margin of the last block, its own or collapsed with the ones of its ancestors
            [100, 1, 0, 99, 0, 0, 69, 0, 50],
            [100, 1, 0, 99, 0, 2, 69, 0, 0, 0, 50, 0, 0],
            [100, 1, 0, 99, 0, 2, 69, 0, 0, 0, 0, 0, 225],

            // The margins between two blocks, after and before the break
            [100, 2, 0, 99, 0, 1, 69, 0, 0, 0, 10, 0, 19, 0, 0],
            [100, 2, 0, 99, 0, 1, 69, 0, 0, 0, 225, 0, 19, 0, 0],
            [100, 2, 0, 99, 0, 0, 69, 0, 0, 1, 19, 0, 0, 40, 0],
        ];

        for (var i = 0; i < scenarios.Length; i++)
        {
            yield return ("paged-margins-" + i.ToString(CultureInfo.InvariantCulture), scenarios[i]);
        }
    }
}
