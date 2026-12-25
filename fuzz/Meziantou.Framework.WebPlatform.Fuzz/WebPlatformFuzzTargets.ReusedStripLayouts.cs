using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the layouts used again in the layout of a strip (the pages of a printed document, the columns of a multi-column
/// container): a box measured then laid out by its parent (the items of the grid and flex containers, the cells, the MathML elements)
/// is laid out once when its two layouts are the same, and its fragmentation reads what the layout recorded (the tracks and the lines of the containers,
/// the positions of the floats...). The input is decoded to a small tree of boxes, which is printed and laid out in columns with and
/// without these layouts: the fragments are the same.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int ReusedStripLayoutsMaxBoxes = 12;

    private static readonly string[] ReusedStripLayoutsKinds =
    [
        "<div style='{0}'>|</div>",
        "<div style='display: grid; {0}'>|</div>",
        "<div style='display: grid; grid-template-columns: 1fr 1fr; {0}'>|</div>",
        "<div style='display: grid; grid-template-rows: 40px 1fr; {0}'>|</div>",
        "<div style='display: flex; {0}'>|</div>",
        "<div style='display: flex; flex-direction: column; {0}'>|</div>",
        "<div style='display: flex; flex-wrap: wrap; {0}'>|</div>",
        "<table style='{0}'><thead><tr><td>h<td>h</thead><tr><td>x<td>|<tr><td>y<td>z</table>",
        "<table style='border-collapse: collapse; {0}'><tr><td>|<tr><td>y</table>",
        "<div style='float: left; {0}'>|</div>",
        "<div style='display: flow-root; {0}'>|</div>",
        "<div style='display: inline-block; {0}'>|</div>",
        "<div style='columns: 2; {0}'>|</div>",
        "<div style='display: grid; grid: subgrid / subgrid; {0}'>|</div>",
        "<div style='display: grid-lanes; grid-template-columns: 1fr 1fr; {0}'>|</div>",
        "<fieldset style='{0}'><legend>l</legend>|</fieldset>",
    ];

    private static readonly string[] ReusedStripLayoutsStyles =
    [
        "",
        "padding: 5px",
        "margin: 20px 0",
        "height: 90px",
        "height: 50%",
        "min-height: min-content",
        "max-height: 45px",
        "align-self: start",
        "align-items: center",
        "align-items: baseline",
        "break-inside: avoid",
        "break-before: always",
        "border: 3px solid",
        "width: 60%",
        "clear: both",
        "vertical-align: bottom",
    ];

    [FuzzTarget("webplatform-reused-strip-layouts", MaxLength = 1 + (ReusedStripLayoutsMaxBoxes * 2))]
    [FuzzSeedSource(nameof(GetReusedStripLayoutsSeeds))]
    internal static void ReusedStripLayouts(ReadOnlySpan<byte> data)
    {
        if (data.Length < 3)
            return;

        // Each box is two bytes: its kind (4 bits), whether it has text before its children (1 bit), the number of its ancestors closed
        // before it (3 bits), and two styles (4 bits each)
        var pageHeight = 60 + (data[0] % 128);
        var html = new StringBuilder("<!DOCTYPE html><style>body { margin: 0; font: 10px/15px Arial } thead { break-inside: avoid }</style>");
        var isPrinted = data[0] < 128;
        if (isPrinted)
        {
            // (the pages of another inline size: the content after the first page is laid out again, from the break)
            if (data[0] % 2 != 0)
            {
                html.Append(CultureInfo.InvariantCulture, $"<style>@page {{ size: 300px {pageHeight}px }} @page :first {{ size: 200px {pageHeight}px }}</style>");
            }
        }
        else
        {
            html.Append(CultureInfo.InvariantCulture, $"<div style='columns: 2; column-fill: auto; height: {pageHeight}px'>");
        }

        var ends = new Stack<string>();
        for (var i = 1; i + 1 < data.Length && i < ReusedStripLayoutsMaxBoxes * 2; i += 2)
        {
            for (var closed = data[i] >> 5; closed > 0 && ends.Count > 0; closed--)
            {
                html.Append("end").Append(ends.Pop());
            }

            var parts = ReusedStripLayoutsKinds[data[i] & 15].Split('|');
            html.Append(parts[0].Replace("{0}", $"{ReusedStripLayoutsStyles[data[i + 1] & 15]}; {ReusedStripLayoutsStyles[data[i + 1] >> 4]}", StringComparison.Ordinal));
            ends.Push(parts[1]);
            if ((data[i] & 16) != 0)
            {
                html.Append("some words of text ");
            }
        }

        html.Append("the last words");
        while (ends.TryPop(out var end))
        {
            html.Append(end);
        }

        var document = html.ToString();
        var reused = GetFragments(document, isPrinted, pageHeight, reusesLayouts: true);
        var expected = GetFragments(document, isPrinted, pageHeight, reusesLayouts: false);
        for (var i = 0; i < Math.Min(reused.Count, expected.Count); i++)
        {
            FuzzAssert.True(reused[i] == expected[i], $"The fragment {i} is {reused[i]} instead of {expected[i]}: {document}");
        }

        FuzzAssert.True(reused.Count == expected.Count, $"{reused.Count} fragments instead of {expected.Count}: {document}");

        static List<string> GetFragments(string html, bool isPrinted, int pageHeight, bool reusesLayouts)
        {
            var result = new List<string>();
            using var context = new BrowsingContext(new BrowsingContextOptions { TimeProvider = FrozenTimeProvider.Instance, Viewport = new ViewportOptions { Width = 300, Height = 400 } });
            var document = context.Navigate("https://example.com/", _ => html);
            var previous = LayoutEngine.IsLayoutCacheEnabled;
            LayoutEngine.IsLayoutCacheEnabled = reusesLayouts;
            try
            {
                if (isPrinted)
                {
                    using var session = document.BeginPrint(new PrintOptions { PageWidth = 300, PageHeight = pageHeight, MarginTop = 0, MarginRight = 0, MarginBottom = 0, MarginLeft = 0 });
                    foreach (var page in session.GetPages())
                    {
                        AddFragments(page.Content, depth: 0);
                    }
                }
                else
                {
                    AddFragments(document.GetLayoutEngine().EnsureLayout()!, depth: 0);
                }
            }
            finally
            {
                LayoutEngine.IsLayoutCacheEnabled = previous;
            }

            return result;

            void AddFragments(Fragment fragment, int depth)
            {
                var name = fragment switch
                {
                    BoxFragment box => box.Box.Element?.LocalName ?? box.Box.Kind.ToString(),
                    TextFragment text => $"\"{text.Run.Data[text.Start..text.End]}\"",
                    _ => fragment.GetType().Name,
                };
                result.Add(string.Create(CultureInfo.InvariantCulture, $"{depth}:{name} at {fragment.Offset.X:0.##},{fragment.Offset.Y:0.##} of {fragment.Size.Width:0.##}x{fragment.Size.Height:0.##}"));
                foreach (var child in fragment.ChildrenSpan)
                {
                    AddFragments(child, depth + 1);
                }
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetReusedStripLayoutsSeeds()
    {
        foreach (var (height, suffix) in new (byte, string)[] { (20, "print-"), (21, "print-widths-"), (148, "columns-") })
        {
            // Each kind of box nested in itself, with contents taller than a page
            for (var i = 0; i < ReusedStripLayoutsKinds.Length; i++)
            {
                yield return ("reused-strip-layouts-" + suffix + i.ToString(CultureInfo.InvariantCulture), [height, (byte)(i | 16), 0, (byte)(i | 16), 1, (byte)(i | 16), 0, (byte)(16 | 32), 3, 16 | 32, 2, 16, 3]);
            }

            // Each kind of box in a multi-column container nested in the columns or in the pages, after a table
            for (var i = 0; i < ReusedStripLayoutsKinds.Length; i++)
            {
                yield return ("reused-strip-layouts-" + suffix + "nested-columns-" + i.ToString(CultureInfo.InvariantCulture), [height, 12, 0, 7 | 16, 3, 7 | 16, 0, (byte)(i | 16 | 64), 1, 16, 3, 16 | 32, 10]);
            }

            // Floats and flow roots beside them in the items of a grid, in a flex item
            yield return ("reused-strip-layouts-" + suffix + "floats", [height, 4, 0, 1, 0, 9 | 16, 3, 10 | 16 | 32, 1, 16, 14, 9, 3, 16 | 32, 2]);

            // A table and a flex container in the areas of nested grids, with percentages
            yield return ("reused-strip-layouts-" + suffix + "mixed", [height, 1, 3, 2, 4, 7 | 16, 15, 5 | 16, 9, 16, 4, 16 | 64, 11, 8, 0x83]);
        }
    }
}
