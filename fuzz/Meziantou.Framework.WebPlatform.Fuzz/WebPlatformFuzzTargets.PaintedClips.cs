using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Html;
using Meziantou.Framework.WebPlatform.Rendering;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the clips and of the positions of the painted boxes: the input is decoded to nested boxes that clip their overflow, have a
/// clip rectangle, are positioned, float or establish a stacking context. Each box is painted once, at the position given by the
/// layout, clipped by its containing blocks that clip their overflow and by the clip rectangles of its ancestors in the document: the
/// painting shares the clips and the positions of the nested boxes, the target finds them by walking up all the ancestors.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int PaintedClipsMaxBoxes = 40;

    /// <summary>The number of boxes without style added at once: a few of them give the depth from which the painting keeps the positions of the ancestors.</summary>
    private const int PaintedClipsPlainBoxes = 60;
    private const int PaintedClipsMaxPlainGroups = 5;

    private static readonly string[] PaintedClipsPositions =
    [
        "",
        "position: relative; ",
        "position: absolute; ",
        "position: absolute; left: 6px; top: 4px; ",
        "position: fixed; ",
        "position: fixed; left: 3px; top: 5px; ",
        "float: left; ",
        "position: absolute; clip: rect(1px, 30px, 20px, 2px); ",
    ];

    private static readonly string[] PaintedClipsEffects = ["", "z-index: 1; ", "z-index: -1; ", "opacity: 0.5; "];

    private static readonly string[] PaintedClipsOverflows = ["", "overflow: hidden; ", "overflow: clip; ", "overflow: hidden; "];

    [FuzzTarget("webplatform-painted-clips")]
    [FuzzSeedSource(nameof(GetPaintedClipsSeeds))]
    public static void PaintedClips(ReadOnlySpan<byte> data)
    {
        // Each box is a byte for its style (0 ends a box, 255 adds nested boxes without style) and a byte for its size and its margin
        var markup = new StringBuilder("<!DOCTYPE html><style>body { margin: 0 }</style>");
        var open = new Stack<int>();
        var boxCount = 0;
        var plainGroupCount = 0;
        for (var i = 0; i < data.Length && boxCount < PaintedClipsMaxBoxes; i++)
        {
            var style = data[i];
            if (style == 0)
            {
                if (open.TryPop(out var count))
                {
                    markup.Insert(markup.Length, "</div>", count);
                }
            }
            else if (style == 255)
            {
                if (plainGroupCount++ < PaintedClipsMaxPlainGroups)
                {
                    markup.Insert(markup.Length, "<div>", PaintedClipsPlainBoxes);
                    open.Push(PaintedClipsPlainBoxes);
                }
            }
            else
            {
                i++;
                var size = i < data.Length ? data[i] : 0;
                markup.Append(CultureInfo.InvariantCulture, $"<div id=b{boxCount} style='background: rgb(255, 0, 0); margin-left: {size % 8}px; width: {20 + (size / 8)}px; height: {50 - (size / 8)}px; ")
                    .Append(PaintedClipsPositions[style % 8]).Append(PaintedClipsEffects[style / 8 % 4]).Append(PaintedClipsOverflows[style / 32 % 4]).Append("'>");
                open.Push(1);
                boxCount++;
            }
        }

        using var context = new BrowsingContext();
        var document = context.Navigate("https://example.com/", _ => markup.ToString());
        context.EventLoop.RunUntilIdle();
        var engine = document.GetLayoutEngine();
        var painted = new HashSet<Element>();
        var clips = new Stack<PhysicalRect?>();
        PhysicalRect? clip = null;
        foreach (var item in document.GetDisplayList()!.Items)
        {
            switch (item)
            {
                case SaveItem or SaveLayerItem:
                    clips.Push(clip);
                    break;

                case RestoreItem:
                    clip = clips.Pop();
                    break;

                case ClipRectItem clipItem:
                    clip = Intersect(clip, clipItem.Rect);
                    break;

                case DrawRectItem { Source: Element { Id: ['b', ..] } element } draw:
                    FuzzAssert.True(painted.Add(element), $"the box {element.Id} is painted twice: {markup}");
                    var fragment = engine.GetFragments(element)[0];
                    FuzzAssert.True(fragment.GetRectInRoot() == draw.Rect, $"the box {element.Id} is painted at {draw.Rect} instead of {fragment.GetRectInRoot()}: {markup}");
                    if (!EscapesClipRectangleOutsideOfStackingContext(fragment))
                    {
                        FuzzAssert.True(GetExpectedClip(fragment) == clip, $"the clip of the box {element.Id} is {clip} instead of {GetExpectedClip(fragment)}: {markup}");
                    }

                    break;
            }
        }

        FuzzAssert.Equal(boxCount, painted.Count, $"the number of painted boxes: {markup}");

        PhysicalRect? GetExpectedClip(BoxFragment fragment)
        {
            PhysicalRect? result = null;
            for (var ancestor = fragment.Parent; ancestor is not null; ancestor = ancestor.Parent)
            {
                if (ancestor is BoxFragment { ClipsOverflow: true, Parent: not null } clipper)
                {
                    result = Intersect(result, clipper.OverflowClipRect.Translate(clipper.GetOffsetInRoot()));
                }
            }

            for (var box = fragment.Box; box is not null; box = box.Parent)
            {
                if (engine.GetFirstFragment(box) is BoxFragment clipper && Painter.GetCssClipRect(clipper) is { } rect)
                {
                    result = Intersect(result, rect.Translate(clipper.GetOffsetInRoot()));
                }
            }

            return result;
        }

        // The painting does not apply a clip rectangle to the boxes whose containing block is outside of the clipped box when there is a
        // stacking context between them: their clip is not checked
        bool EscapesClipRectangleOutsideOfStackingContext(BoxFragment fragment)
        {
            var containingBlocks = new HashSet<LayoutBox>();
            for (Fragment? ancestor = fragment; ancestor is not null; ancestor = ancestor.Parent)
            {
                if (ancestor is BoxFragment { Box: { } containingBlock })
                {
                    containingBlocks.Add(containingBlock);
                }
            }

            var isInStackingContext = false;
            for (var box = fragment.Box.Parent; box is not null; box = box.Parent)
            {
                if (engine.GetFirstFragment(box) is not BoxFragment ancestor)
                    continue;

                if (isInStackingContext && !containingBlocks.Contains(box) && Painter.GetCssClipRect(ancestor) is not null)
                    return true;

                isInStackingContext |= ancestor.EstablishesStackingContext;
            }

            return false;
        }

        // (the empty intersections are the same clip)
        static PhysicalRect? Intersect(PhysicalRect? clip, PhysicalRect rect)
        {
            if (clip is not { } current)
                return rect.IsEmpty ? PhysicalRect.Empty : rect;

            var left = Math.Max(current.Left, rect.Left);
            var top = Math.Max(current.Top, rect.Top);
            var right = Math.Min(current.Right, rect.Right);
            var bottom = Math.Min(current.Bottom, rect.Bottom);
            return right <= left || bottom <= top ? PhysicalRect.Empty : new PhysicalRect(left, top, right - left, bottom - top);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetPaintedClipsSeeds()
    {
        // The style of a box: its position (0-7), its effect (0-3) and its overflow (0-3)
        static byte Style(int position, int effect = 0, int overflow = 0) => (byte)(position + (8 * effect) + (32 * overflow) + 128);

        byte[][] inputs =
        [
            // Nested boxes that clip their overflow, then a sibling
            [Style(0, overflow: 1), 1, Style(0, overflow: 1), 9, Style(0, overflow: 2), 17, 0, 0, Style(0), 3],

            // The containing block of an absolutely positioned box is outside of a box that clips it, and of its stacking context
            [Style(1, overflow: 1), 1, Style(0, overflow: 1), 9, Style(0, effect: 3), 0, Style(0, overflow: 1), 2, Style(0, effect: 3), 1, Style(3), 4, 0, Style(1, overflow: 1), 5, Style(3), 8],

            // A fixed positioned box and a float in boxes with a clip rectangle
            [Style(7, overflow: 1), 0, Style(7), 5, Style(5), 9, 0, Style(6, overflow: 1), 1, Style(6), 2],

            // Nested stacking contexts
            [Style(1, effect: 1, overflow: 1), 1, Style(1, effect: 2, overflow: 1), 1, Style(3, effect: 1, overflow: 1), 1, Style(4, effect: 3), 1],

            // Deeply nested boxes
            [Style(1, overflow: 1), 1, 255, 255, 255, Style(0, overflow: 1), 7, Style(3), 4, 255, 255, Style(5), 1],
        ];

        for (var i = 0; i < inputs.Length; i++)
        {
            yield return ("painted-clips-" + i.ToString(CultureInfo.InvariantCulture), inputs[i]);
        }
    }
}
