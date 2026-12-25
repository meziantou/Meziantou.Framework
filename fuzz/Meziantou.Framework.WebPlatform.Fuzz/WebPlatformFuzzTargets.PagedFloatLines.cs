using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the floats whose lines are not aligned with the lines of the text beside them: the input is decoded to the height of
/// the pages, to the container (the pages, columns filled one after the other or balanced, columns of a definite height), and to
/// blocks of one or two floats (their sides, their padding, their line height, their number of lines, whether they are in a box)
/// followed by lines of text. Each line is printed exactly once, inside its page: the float and the text break each between
/// their own lines.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    /// <summary>The floats are pushed in a limited number of layouts of the strip (<c>FloatPusher.MaxPasses</c>): the documents have a few floats.</summary>
    private const int PagedFloatLinesMaxBlocks = 2;

    [FuzzTarget("webplatform-paged-float-lines")]
    [FuzzSeedSource(nameof(GetPagedFloatLinesSeeds))]
    [FuzzDictionary(nameof(PagedFloatLinesTokens))]
    internal static void PagedFloatLines(ReadOnlySpan<byte> data)
    {
        var position = 0;
        byte Next(ReadOnlySpan<byte> input) => position < input.Length ? input[position++] : (byte)0;

        var height = 80 + (Next(data) % 128);
        var containerStyle = (Next(data) % 4) switch
        {
            0 => "",
            1 => "columns: 2; column-gap: 0; column-fill: auto",
            2 => "columns: 2; column-gap: 0",
            _ => string.Create(CultureInfo.InvariantCulture, $"columns: 2; column-gap: 0; column-fill: auto; height: {height * 3}px"),
        };

        var leadHeight = Next(data) % 60;
        var blockCount = (Next(data) % PagedFloatLinesMaxBlocks) + 1;
        var expected = new HashSet<string>(StringComparer.Ordinal);
        var markup = new StringBuilder(string.Create(CultureInfo.InvariantCulture, $"<!DOCTYPE html><style>body {{ margin: 0; font: 10px/1 Ahem; orphans: 1; widows: 1 }} @page {{ size: 400px {height}px; margin: 0 }}</style><div style='height: {leadHeight}px'></div><div style='{containerStyle}'>"));
        for (var i = 0; i < blockCount; i++)
        {
            var flags = Next(data);
            var isInBox = (flags & 0x40) != 0;
            if (isInBox)
            {
                markup.Append("<div style='padding-top: 3px'>");
            }

            AppendFloat((flags & 1) != 0 ? "left" : "right", 'f', Next(data), Next(data));
            if ((flags & 0x20) != 0)
            {
                AppendFloat((flags & 2) != 0 ? "left" : "right", 'g', Next(data), Next(data));
            }

            var margin = (flags >> 2) & 7;
            markup.Append(CultureInfo.InvariantCulture, $"<p style='margin: {margin}px 0'>");
            AppendLines('t', i, Next(data) % 48);
            markup.Append("</p>");
            if (isInBox)
            {
                markup.Append("</div>");
            }

            void AppendFloat(string side, char prefix, byte style, byte lineCount)
            {
                markup.Append(CultureInfo.InvariantCulture, $"<div style='float: {side}; width: 60px; padding-top: {style & 15}px; line-height: {10 + (style >> 5)}px'>");
                AppendLines(prefix, i, (lineCount % 40) + 1);
                markup.Append("</div>");
            }
        }

        markup.Append("</div>");

        using var context = new BrowsingContext();
        var document = context.Navigate("https://example.com/", _ => markup.ToString());
        context.EventLoop.RunUntilIdle();
        using var session = document.BeginPrint(new PrintOptions { PageWidth = 400, PageHeight = height });
        var printed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var page in session.GetPages())
        {
            Visit(page.Content, page.Index, top: 0);
        }

        FuzzAssert.Equal(expected.Count, printed.Count, $"the number of lines printed: {markup}");

        void AppendLines(char prefix, int block, int count)
        {
            for (var line = 0; line < count; line++)
            {
                var text = string.Create(CultureInfo.InvariantCulture, $"{prefix}{block}x{line}");
                expected.Add(text);
                markup.Append(line > 0 ? "<br>" : "").Append(text);
            }
        }

        void Visit(Fragment fragment, int index, double top)
        {
            top += fragment.Offset.Y;
            if (fragment is TextFragment text && text.Run.Data[text.Start..text.End].Trim() is { Length: > 0 } line)
            {
                FuzzAssert.True(printed.Add(line), $"the line {line} is printed twice: {markup}");
                FuzzAssert.True(top >= -PagedInlineSizeTolerance && top + fragment.Size.Height <= height + PagedInlineSizeTolerance, string.Create(CultureInfo.InvariantCulture, $"the line {line} is at {top} in the page {index}, which is {height}px tall: {markup}"));
            }

            foreach (var child in fragment.ChildrenSpan)
            {
                Visit(child, index, top);
            }
        }
    }

    /// <summary>The seeds: the scenarios of the unit tests, a float 5px below the text beside it, in each container, on one side, on both sides, and in a box.</summary>
    private static IEnumerable<(string Name, byte[] Data)> GetPagedFloatLinesSeeds()
    {
        for (byte container = 0; container < 4; container++)
        {
            var name = "paged-float-lines-" + container.ToString(CultureInfo.InvariantCulture);
            yield return (name, [20, container, 0, 0, 0x01, 5, 29, 47]);
            yield return (name + "-both-sides", [20, container, 0, 0, 0x21, 5, 11, 3, 24, 47]);
            yield return (name + "-in-box", [20, container, 10, 1, 0x41, 5, 29, 40, 0x09, 0xE5, 12, 30]);
        }
    }

    private static byte[][] PagedFloatLinesTokens => FuzzDictionary.Binary("\u0001\u0005\u001D", "\u0021\u0005\u000B\u0003\u0018", "\u0041\u0005\u001D", "\u00E5");
}
