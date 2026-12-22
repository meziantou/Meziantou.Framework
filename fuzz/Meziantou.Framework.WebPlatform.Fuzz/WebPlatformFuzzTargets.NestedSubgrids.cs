using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Html;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the measures of the nested subgrids, which are kept with the tracks given by their parent: the input is decoded to a
/// small tree of grids and subgrids, which is laid out, changed and laid out again. The second layout uses the measures of the first one,
/// and has the same fragments as a layout that does not keep any measure. The boxes are then nested in each other again and again, and
/// their layout allocates a bounded memory.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int NestedSubgridsMaxBoxes = 7;
    private const int NestedSubgridsDepth = 14;
    private const long NestedSubgridsMaxAllocatedBytes = 1024L * 1024 * 1024;

    private static readonly string[] NestedSubgridsTracks =
    [
        "",
        "grid-template-columns: subgrid; ",
        "grid-template-rows: subgrid; ",
        "grid-template: subgrid / subgrid; ",
        "grid-template: 1fr 2fr / subgrid; ",
        "grid-template: subgrid / auto auto; ",
        "display: grid-lanes; grid-template-columns: subgrid; ",
        "display: grid-lanes; grid-template-rows: subgrid; ",
    ];

    // (not the scroll containers: their scrollbars also depend on their previous layouts)
    private static readonly string[] NestedSubgridsStyles =
    [
        "",
        "align-items: baseline; ",
        "align-items: last baseline; ",
        "justify-items: baseline; ",
        "writing-mode: vertical-rl; ",
        "writing-mode: vertical-lr; direction: rtl; ",
        "padding: 1px 2px 3px 4px; ",
        "gap: 5px; ",
        "margin: 2px 7px; ",
        "grid-column: span 2; ",
        "grid-row: span 2; ",
        "height: 60px; ",
        "height: 50%; ",
        "align-self: start; ",
        "justify-self: center; ",
        "font-size: 20px; ",
    ];

    [FuzzTarget("webplatform-nested-subgrids", MaxLength = NestedSubgridsMaxBoxes * 2)]
    [FuzzSeedSource(nameof(GetNestedSubgridsSeeds))]
    internal static void NestedSubgrids(ReadOnlySpan<byte> data)
    {
        // Each box is two bytes: its tracks (3 bits), the text before its children (1 bit), whether it closes its parent (1 bit), and
        // two styles (4 bits each)
        var count = data.Length / 2;
        if (count == 0)
            return;

        const string Head = "<!DOCTYPE html><style>body { margin: 0 } div { display: grid }</style><div id=root style='grid-template-columns: auto auto'>";
        var tree = new StringBuilder(Head);
        var depth = 0;
        for (var i = 0; i < count; i++)
        {
            if ((data[i * 2] & 16) != 0 && depth > 0)
            {
                tree.Append("b c</div>");
                depth--;
            }

            tree.Append(GetBox(data[i * 2], data[(i * 2) + 1]));
            depth++;
        }

        CheckNestedSubgridsLayout(tree.Append("<i id=leaf>word word</i>").ToString());

        var chain = new StringBuilder(Head);
        for (var i = 0; i < NestedSubgridsDepth; i++)
        {
            chain.Append(GetBox(data[i % count * 2], data[(i % count * 2) + 1]));
        }

        var html = chain.Append("<i>word word</i>").ToString();
        using var context = new BrowsingContext();
        var document = context.Navigate("https://example.com/", _ => html);
        context.EventLoop.RunUntilIdle();
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        document.GetLayoutEngine().EnsureLayout();
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        FuzzAssert.True(allocated < NestedSubgridsMaxAllocatedBytes, $"the layout allocated {allocated} bytes: {html}");

        static string GetBox(byte tracks, byte styles)
            => $"<div style='{NestedSubgridsTracks[tracks % 8]}{NestedSubgridsStyles[styles % 16]}{NestedSubgridsStyles[styles >> 4]}'>{((tracks & 8) != 0 ? "a b" : "")}";
    }

    private static void CheckNestedSubgridsLayout(string html)
    {
        using var context = new BrowsingContext();
        var document = context.Navigate("https://example.com/", _ => html);
        context.EventLoop.RunUntilIdle();
        var previous = LayoutEngine.VerifyIncrementalLayout;
        LayoutEngine.VerifyIncrementalLayout = true;
        try
        {
            // (the verification throws when the fragments differ)
            document.GetLayoutEngine().EnsureLayout();
            document.GetElementById("leaf")!.SetAttribute("style", "font-size: 30px");
            document.GetLayoutEngine().EnsureLayout();
            document.GetElementById("root")!.SetAttribute("style", "grid-template-columns: 100px 1fr");
            document.GetLayoutEngine().EnsureLayout();
        }
        catch (InvalidOperationException ex)
        {
            FuzzAssert.Fail($"{ex.Message}: {html}");
        }
        finally
        {
            LayoutEngine.VerifyIncrementalLayout = previous;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetNestedSubgridsSeeds()
    {
        // Each kind of tracks nested in itself, alone and with the baselines, then mixed ones
        for (var i = 0; i < NestedSubgridsTracks.Length; i++)
        {
            yield return ("nested-subgrids-" + i.ToString(CultureInfo.InvariantCulture), [(byte)i, 0, (byte)i, 0, (byte)i, 0]);
            yield return ("nested-subgrids-baseline-" + i.ToString(CultureInfo.InvariantCulture), [(byte)(i + 8), 0x21, (byte)(i + 8), 0x31]);
        }

        yield return ("nested-subgrids-orthogonal", [2, 0, 1, 4, 2, 5]);
        yield return ("nested-subgrids-siblings", [3, 9, 1 + 8, 6, 2 + 16, 10, 4 + 16, 0x87, 3 + 8, 0xF2]);
        yield return ("nested-subgrids-mixed", [0, 15, 0 + 8, 11, 2, 0x32, 2, 10, 4, 6]);
    }
}
