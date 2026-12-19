using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the floats on pages of other inline sizes: the input is decoded to the margins of the first page and of the
/// left pages, which give them another inline size than the right pages, to the height of the pages, and to blocks of a float
/// (its side, its inline size, its block size, whether it avoids breaks inside it) followed by a paragraph and its margin. The
/// content of a page of another inline size is laid out again in its page area, from the break: each word of the paragraphs is
/// laid out once, and each float is printed, whole at most once (a float printed in a page before the break is not printed again
/// after it; a float broken by a break has shorter fragments).
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int PagedFloatsMaxBlocks = 10;

    [FuzzTarget("webplatform-paged-floats")]
    [FuzzSeedSource(nameof(GetPagedFloatsSeeds))]
    [FuzzDictionary(nameof(PagedFloatsTokens))]
    internal static void PagedFloats(ReadOnlySpan<byte> data)
    {
        var position = 0;
        byte Next(ReadOnlySpan<byte> input) => position < input.Length ? input[position++] : (byte)0;

        // (the page areas are 301px to 400px wide, and 120px to 375px tall)
        var firstMargin = Next(data) % 100;
        var leftMargin = Next(data) % 100;
        var height = 120 + Next(data);
        var blockCount = (Next(data) % PagedFloatsMaxBlocks) + 1;
        var markup = new StringBuilder(string.Create(CultureInfo.InvariantCulture, $"<!DOCTYPE html><style>body {{ margin: 0; font: 10px/1 Ahem }} @page {{ size: 400px {height}px; margin: 0 }} @page :first {{ margin-right: {firstMargin}px }} @page :left {{ margin-left: {leftMargin}px }}</style>"));
        var words = 0;
        var floatHeights = new int[blockCount];
        for (var i = 0; i < blockCount; i++)
        {
            var flags = Next(data);
            floatHeights[i] = 10 + (Next(data) % (height / 2));
            var wordCount = Next(data) % 40;
            var avoidsBreaks = (flags & 0x80) != 0;
            markup.Append(CultureInfo.InvariantCulture, $"<div id=f{i} style='float: {((flags & 1) != 0 ? "left" : "right")}; width: {40 + (((flags >> 1) & 7) * 10)}px; height: {floatHeights[i]}px{(avoidsBreaks ? "; break-inside: avoid" : "")}'></div>");
            markup.Append(CultureInfo.InvariantCulture, $"<p style='margin: 0 0 {((flags >> 4) & 7) * 2}px'>{string.Join(' ', Enumerable.Repeat("XXXX", wordCount))}</p>");
            words += wordCount;
        }

        using var context = new BrowsingContext();
        var document = context.Navigate("https://example.com/", _ => markup.ToString());
        context.EventLoop.RunUntilIdle();
        using var session = document.BeginPrint(new PrintOptions { PageWidth = 400, PageHeight = height });
        var pages = session.GetPages();
        FuzzAssert.True(pages.Count > 0, "the document has a page");

        // (the fragments of each float as tall as it: a float broken by a page break has shorter fragments)
        var wholeFragments = new int[blockCount];
        var fragments = new int[blockCount];
        var laidOutWords = 0;
        foreach (var page in pages)
        {
            Visit(page.Content, page.Index, top: 0);
        }

        for (var i = 0; i < blockCount; i++)
        {
            FuzzAssert.True(fragments[i] >= 1, string.Create(CultureInfo.InvariantCulture, $"the float {i} is not printed: {markup}"));
            FuzzAssert.True(wholeFragments[i] <= 1, string.Create(CultureInfo.InvariantCulture, $"the float {i} is printed whole {wholeFragments[i]} times: {markup}"));
        }

        FuzzAssert.Equal(words, laidOutWords, $"the number of words laid out in the pages: {markup}");

        void Visit(Fragment fragment, int index, double top)
        {
            FuzzAssert.True(double.IsFinite(fragment.Offset.X) && double.IsFinite(fragment.Offset.Y) && double.IsFinite(fragment.Size.Width) && double.IsFinite(fragment.Size.Height), "the rectangle of a fragment is finite");
            if (fragment is BoxFragment { Box: { Element: { } element, PseudoElement: null } } && element.Id is ['f', .. var number] && int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var floatIndex) && floatIndex < blockCount)
            {
                fragments[floatIndex]++;
                if (fragment.Size.Height >= floatHeights[floatIndex] - PagedInlineSizeTolerance)
                {
                    wholeFragments[floatIndex]++;
                }
            }

            // (as in the target of the pages of another inline size: the rest of a sliced line, above the top of the next page, is not another line)
            top += fragment.Offset.Y;
            if (fragment is TextFragment text && top >= -PagedInlineSizeTolerance)
            {
                laidOutWords += text.Run.Data[text.Start..text.End].Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
            }

            foreach (var child in fragment.ChildrenSpan)
            {
                Visit(child, index, top);
            }
        }
    }

    /// <summary>
    /// The seeds: the scenarios of the unit tests (floats of 80x60 that avoid breaks before paragraphs of 12 words, on pages of
    /// several heights whose left ones are narrower) and of the print corpus (floats on the left and on the right, on a first page
    /// and left pages that are narrower).
    /// </summary>
    private static IEnumerable<(string Name, byte[] Data)> GetPagedFloatsSeeds()
    {
        foreach (var height in new byte[] { 80, 105, 130 })
        {
            yield return ("paged-floats-" + height.ToString(CultureInfo.InvariantCulture), Blocks(0, 50, height, 0xD8));
        }

        yield return ("paged-floats-journal", Blocks(90, 90, 200, 0xB4));

        // (6 blocks: their flags, the block size of their float less 10px, the number of words of their paragraph; every second
        // float is on the left)
        static byte[] Blocks(byte firstMargin, byte leftMargin, byte height, byte flags)
            => [firstMargin, leftMargin, height, 5, .. Enumerable.Range(0, 6).SelectMany(i => new byte[] { (byte)(flags | (i % 2)), 50, 12 })];
    }

    private static byte[][] PagedFloatsTokens => FuzzDictionary.Binary("\u00D82\u000C", "\u00D92\u000C", "\u0080", "\u0001");
}
