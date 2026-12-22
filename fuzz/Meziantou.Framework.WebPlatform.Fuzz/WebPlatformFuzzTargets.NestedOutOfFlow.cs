using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Html;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the absolutely positioned descendants of deeply nested boxes: the input is decoded to a few boxes, some of them being
/// containing blocks, nested in each other again and again, with absolutely and fixed positioned children. Each positioned child is at its
/// static position, which is the position of the empty block that precedes it, and the fragments of a containing block are in tree order.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int NestedOutOfFlowMaxBoxes = 12;
    private const int NestedOutOfFlowDepth = 300;

    // (the lengths are multiples of 1/8 px: the sums of the offsets are exact)
    private static readonly string[] NestedOutOfFlowStyles =
    [
        "",
        "padding: 0.125px 0 0 0.25px; ",
        "position: relative; left: 0.5px; top: 0.125px; ",
        "transform: translate(0); ",
        "overflow: hidden; padding-left: 0.125px; ",
        "display: inline-block; vertical-align: top; ",
        "display: flex; flex-direction: column; align-items: flex-start; ",
        "contain: layout; border-left: 1px solid; ",
    ];

    [FuzzTarget("webplatform-nested-out-of-flow")]
    [FuzzSeedSource(nameof(GetNestedOutOfFlowSeeds))]
    public static void NestedOutOfFlow(ReadOnlySpan<byte> data)
    {
        // Each box is a byte: its style (3 bits), its positioned children (absolute: 1 bit, fixed: 1 bit), whether they follow the
        // nested box (1 bit), and the number of boxes it stands for (2 bits)
        var input = data[..Math.Min(data.Length, NestedOutOfFlowMaxBoxes)];
        if (input.IsEmpty)
            return;

        var boxes = new List<byte>();
        foreach (var value in input)
        {
            var count = (value >> 6) switch { 0 => 1, 1 => 3, 2 => 20, _ => 60 };
            for (var i = 0; i < count; i++)
            {
                boxes.Add(value);
            }
        }

        var markup = new StringBuilder("<!DOCTYPE html><style>body { margin: 0 } i { display: block } p { position: absolute; margin: 0 } b { position: fixed }");
        for (var i = 0; i < NestedOutOfFlowStyles.Length; i++)
        {
            markup.Append(CultureInfo.InvariantCulture, $" .b{i} {{ {NestedOutOfFlowStyles[i]}}}");
        }

        markup.Append("</style>");
        for (var i = 0; i < NestedOutOfFlowDepth; i++)
        {
            var box = boxes[i % boxes.Count];
            markup.Append(CultureInfo.InvariantCulture, $"<div class=b{box % 8}>{(IsBeforeNestedBox(box) ? GetChildren(box) : "")}");
        }

        for (var i = NestedOutOfFlowDepth - 1; i >= 0; i--)
        {
            var box = boxes[i % boxes.Count];
            markup.Append(IsBeforeNestedBox(box) ? "" : GetChildren(box)).Append("</div>");
        }

        // A positioned box of a line follows the positioned descendants of the inline-block boxes of the line
        var checksOrder = !boxes.Exists(box => box % 8 == 5);
        var html = markup.ToString();
        ExceptionDispatchInfo? exception = null;
        var thread = new Thread(() =>
        {
            try
            {
                CheckNestedOutOfFlow(html, checksOrder);
            }
#pragma warning disable CA1031 // The exception is rethrown by the thread of the fuzzer
            catch (Exception ex)
#pragma warning restore CA1031
            {
                exception = ExceptionDispatchInfo.Capture(ex);
            }
        }, 128 * 1024 * 1024);
        thread.Start();
        thread.Join();
        exception?.Throw();

        // (the static position of a child of a flex container is at the start of the container, whatever its siblings are)
        static bool IsBeforeNestedBox(byte box) => (box & 32) == 0 || box % 8 == 6;

        static string GetChildren(byte box) => ((box & 8) != 0 ? "<i></i><p></p>" : "") + ((box & 16) != 0 ? "<i></i><b></b>" : "");
    }

    private static void CheckNestedOutOfFlow(string html, bool checksOrder)
    {
        using var context = new BrowsingContext();
        var document = context.Navigate("https://example.com/", _ => html);
        context.EventLoop.RunUntilIdle();
        var engine = document.GetLayoutEngine();
        var indices = new Dictionary<Fragment, int>();
        foreach (var node in document.QuerySelectorAll("p, b"))
        {
            var element = (Element)node;
            var expected = engine.GetBorderBoxRect(element.PreviousElementSibling!)?.Offset;
            var actual = engine.GetBorderBoxRect(element)?.Offset;
            FuzzAssert.True(expected is not null && expected == actual, $"a positioned box is at {actual} instead of {expected}: {html[..Math.Min(html.Length, 1500)]}");

            var fragment = engine.GetFragments(element)[0];
            var index = fragment.Parent!.ChildrenSpan.IndexOf(fragment);
            FuzzAssert.True(!checksOrder || index > indices.GetValueOrDefault(fragment.Parent, -1), $"the positioned boxes are not in tree order: {html[..Math.Min(html.Length, 1500)]}");
            indices[fragment.Parent] = index;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetNestedOutOfFlowSeeds()
    {
        // Each style nested in itself, with both children, before and after the nested box, then mixed ones
        for (var i = 0; i < NestedOutOfFlowStyles.Length; i++)
        {
            yield return ("nested-out-of-flow-" + i.ToString(CultureInfo.InvariantCulture), [(byte)(i + 24)]);
            yield return ("nested-out-of-flow-after-" + i.ToString(CultureInfo.InvariantCulture), [(byte)(i + 24 + 32)]);
        }

        yield return ("nested-out-of-flow-distant-block", [2 + 16, 1 + 24 + 192, 1 + 8 + 192, 3 + 24, 1 + 24 + 32 + 192]);
        yield return ("nested-out-of-flow-mixed", [2 + 24, 1 + 8 + 128, 5 + 24 + 64, 4 + 16 + 32 + 128, 3, 6 + 24, 7 + 24 + 32, 128]);
    }
}
