using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Html;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the intrinsic sizes of deeply nested boxes: the input is decoded to a few boxes whose sizes depend on their contents (floats,
/// flex containers, grids, tables, orthogonal flows...), nested in each other again and again. The document is laid out on a small
/// stack, where the recursions of the layout continue on new threads, and on a stack that is large enough for them: each box has the
/// same rectangle in both.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int NestedIntrinsicSizesMaxBoxes = 6;
    private const int NestedIntrinsicSizesDepth = 240;

    private static readonly string[] NestedIntrinsicSizesStyles =
    [
        "",
        "float: left; ",
        "position: absolute; ",
        "width: fit-content; ",
        "width: min-content; ",
        "min-width: max-content; ",
        "display: inline-block; ",
        "display: flex; ",
        "display: flex; flex-direction: column; ",
        "display: inline-flex; flex-wrap: wrap; ",
        "display: grid; ",
        "display: inline-grid; grid-template-columns: auto 1fr; ",
        "display: table; ",
        "display: table-cell; ",
        "float: left; aspect-ratio: 1; ",
        "contain: inline-size; ",
    ];

    [FuzzTarget("webplatform-nested-intrinsic-sizes")]
    [FuzzSeedSource(nameof(GetNestedIntrinsicSizesSeeds))]
    public static void NestedIntrinsicSizes(ReadOnlySpan<byte> data)
    {
        // Each box is a byte: its style (4 bits), its writing mode (1 bit), its padding (1 bit) and the text before its child (1 bit)
        var boxes = data[..Math.Min(data.Length, NestedIntrinsicSizesMaxBoxes)];
        if (boxes.IsEmpty)
            return;

        var markup = new StringBuilder("<!DOCTYPE html><style>body { margin: 0 } #leaf { width: 7px; height: 5px }");
        for (var i = 0; i < boxes.Length; i++)
        {
            markup.Append(CultureInfo.InvariantCulture, $" .b{i} {{ {NestedIntrinsicSizesStyles[boxes[i] % 16]}{((boxes[i] & 16) != 0 ? "writing-mode: vertical-rl; " : "")}{((boxes[i] & 32) != 0 ? "padding-left: 1px; " : "")}}}");
        }

        markup.Append("</style>");
        for (var i = 0; i < NestedIntrinsicSizesDepth; i++)
        {
            var box = boxes[i % boxes.Length];
            markup.Append(CultureInfo.InvariantCulture, $"<div class=b{i % boxes.Length}>{((box & 64) != 0 ? "a b" : "")}");
        }

        markup.Append("<div id=leaf></div>");
        var html = markup.ToString();
        var expected = GetNestedIntrinsicSizesRects(html, 128 * 1024 * 1024);
        var actual = GetNestedIntrinsicSizesRects(html, 512 * 1024);
        FuzzAssert.Equal(NestedIntrinsicSizesDepth + 1, expected.Count, "the number of boxes");
        for (var i = 0; i < expected.Count; i++)
        {
            FuzzAssert.True(expected[i] == actual[i], $"the box {i} is at {actual[i]} on a small stack, and at {expected[i]} on a large one: {html[..Math.Min(html.Length, 1000)]}");
        }
    }

    private static List<PhysicalRect?> GetNestedIntrinsicSizesRects(string html, int stackSize)
    {
        var rects = new List<PhysicalRect?>();
        ExceptionDispatchInfo? exception = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var context = new BrowsingContext();
                var document = context.Navigate("https://example.com/", _ => html);
                context.EventLoop.RunUntilIdle();
                var engine = document.GetLayoutEngine();
                foreach (var element in document.QuerySelectorAll("div"))
                {
                    rects.Add(engine.GetBorderBoxRect((Element)element));
                }
            }
#pragma warning disable CA1031 // The exception is rethrown by the thread of the fuzzer
            catch (Exception ex)
#pragma warning restore CA1031
            {
                exception = ExceptionDispatchInfo.Capture(ex);
            }
        }, stackSize);
        thread.Start();
        thread.Join();
        exception?.Throw();
        return rects;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetNestedIntrinsicSizesSeeds()
    {
        // Each style nested in itself, then mixed ones
        for (var i = 0; i < NestedIntrinsicSizesStyles.Length; i++)
        {
            yield return ("nested-intrinsic-sizes-" + i.ToString(CultureInfo.InvariantCulture), [(byte)i]);
        }

        yield return ("nested-intrinsic-sizes-orthogonal", [1, 16]);
        yield return ("nested-intrinsic-sizes-mixed", [1, 7 + 32, 10, 12 + 64, 6, 0]);
        yield return ("nested-intrinsic-sizes-mixed-orthogonal", [3 + 16, 8, 13, 2 + 64]);
    }
}
