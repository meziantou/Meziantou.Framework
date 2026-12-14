using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the CSS exclusions (<c>wrap-flow</c>, <c>wrap-through</c>): the input is decoded to a container of a given
/// width (its direction, whether it is the containing block of its exclusion boxes or the initial containing block is), up to
/// four absolutely positioned exclusion boxes (their <c>wrap-flow</c>, position and size), and a paragraph of words of the
/// Ahem font and forced line breaks (whether it does not inherit the wrapping context). The boxes are finite, the layout is
/// the same when it is computed again, and the words of a paragraph that inherits the wrapping context do not overlap the
/// exclusion areas that overlap the content box of the container.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int ExclusionsMaxBoxes = 4;
    private const int ExclusionsMaxWords = 60;

    private static readonly string[] ExclusionsWrapFlows = ["auto", "both", "start", "end", "minimum", "maximum", "clear"];

    /// <summary>The tokens of the target: an exclusion box (its <c>wrap-flow</c>, left, top, width and height), a word, a line break.</summary>
    private static byte[][] ExclusionsTokens => FuzzDictionary.Binary("\u0001Z\u0014P(", "\u0006P(P2", "\u0005", "\u0010");

    /// <summary>Decodes the input to a paragraph next to exclusion boxes, and checks its layout.</summary>
    [FuzzTarget("webplatform-exclusions")]
    [FuzzSeedSource(nameof(GetExclusionsSeeds))]
    [FuzzDictionary(nameof(ExclusionsTokens))]
    public static void Exclusions(ReadOnlySpan<byte> data)
    {
        var position = 0;
        byte Next(ReadOnlySpan<byte> input) => position < input.Length ? input[position++] : (byte)0;

        var flags = Next(data);
        var width = 40 + Next(data);
        var exclusionCount = Next(data) % (ExclusionsMaxBoxes + 1);
        var html = new StringBuilder();
        html.Append(CultureInfo.InvariantCulture, $"<!DOCTYPE html><style>body {{ margin: 0; font: 10px/1 Ahem }}</style><div id=container dir={((flags & 1) != 0 ? "rtl" : "ltr")} style='width: {width}px{((flags & 4) != 0 ? "; position: relative" : "")}'>");
        for (var i = 0; i < exclusionCount; i++)
        {
            var flow = ExclusionsWrapFlows[Next(data) % ExclusionsWrapFlows.Length];
            html.Append(CultureInfo.InvariantCulture, $"<div class=exclusion style='position: absolute; wrap-flow: {flow}; left: {Next(data) - 30}px; top: {(Next(data) / 2) - 10}px; width: {Next(data) / 2}px; height: {Next(data) / 2}px'></div>");
        }

        html.Append(CultureInfo.InvariantCulture, $"<div{((flags & 2) != 0 ? " style='wrap-through: none'" : "")}>");
        for (var count = 0; position < data.Length && count < ExclusionsMaxWords; count++)
        {
            var value = Next(data);
            html.Append(value % 16 == 0 ? "<br>" : string.Create(CultureInfo.InvariantCulture, $"<span class=word>{new string('X', (value % 12) + 1)}</span> "));
        }

        html.Append("</div></div>");

        using var context = new BrowsingContext(new BrowsingContextOptions { TimeProvider = FrozenTimeProvider.Instance });
        var document = context.Navigate("https://example.com/", _ => html.ToString());
        var container = (HtmlElement)document.GetElementById("container")!;
        var words = document.QuerySelectorAll(".word").Cast<Element>().ToArray();
        var exclusions = document.QuerySelectorAll(".exclusion").Cast<Element>().ToArray();
        var rects = GetRects(words);
        foreach (var rect in rects)
        {
            FuzzAssert.True(rect is not { } value || (double.IsFinite(value.X) && double.IsFinite(value.Y) && double.IsFinite(value.Width) && double.IsFinite(value.Height)), "the box of a word is finite");
        }

        // The words of a paragraph in the wrapping context of the exclusion boxes are not in their exclusion areas (the areas that
        // do not overlap the content box of the container in the inline axis do not shorten the lines)
        if ((flags & 2) == 0)
        {
            const double Tolerance = 0.01;
            var exclusionRects = GetRects(exclusions);
            for (var i = 0; i < exclusions.Length; i++)
            {
                if (exclusionRects[i] is not { Width: > 0, Height: > 0 } area || area.X >= width || area.X + area.Width <= 0
                    || exclusions[i].GetAttribute("style")!.Contains("wrap-flow: auto", StringComparison.Ordinal))
                {
                    continue;
                }

                foreach (var rect in rects)
                {
                    if (rect is not { Width: > 0, Height: > 0 } word)
                        continue;

                    var overlaps = word.X < area.X + area.Width - Tolerance && area.X < word.X + word.Width - Tolerance
                        && word.Y < area.Y + area.Height - Tolerance && area.Y < word.Y + word.Height - Tolerance;
                    FuzzAssert.False(overlaps, $"the word at {word} is not in the exclusion area {area}");
                }
            }
        }

        // The layout does not depend on the previous layouts (the exclusion areas of the previous layout are used first)
        container.SetAttribute("style", "width: 1px");
        _ = GetRects(words);
        container.SetAttribute("style", string.Create(CultureInfo.InvariantCulture, $"width: {width}px{((flags & 4) != 0 ? "; position: relative" : "")}"));
        var again = GetRects(words);
        for (var i = 0; i < rects.Length; i++)
        {
            FuzzAssert.Equal(rects[i], again[i], $"the box of the word {i} of the layout computed again");
        }

        PhysicalRect?[] GetRects(Element[] elements) => [.. elements.Select(element => document.GetLayoutEngine().GetBorderBoxRect(element))];
    }

    /// <summary>
    /// The seeds: the scenarios of the unit tests (the lines split around an area, the content on one side of it, below it, in the
    /// initial containing block, out of the wrapping context) and of the WPT tests (an area with a word too wide for its sides),
    /// and several overlapping areas.
    /// </summary>
    private static IEnumerable<(string Name, byte[] Data)> GetExclusionsSeeds()
    {
        byte[][] scenarios =
        [
            // wrap-flow: both, a word too wide for the first segment
            [4, 160, 1, 1, 90, 20, 80, 40, 2, 2, 5, 6, 1],

            // start (right-to-left), minimum, maximum (right-to-left), end
            [5, 160, 1, 2, 90, 20, 80, 20, 3],
            [4, 160, 1, 4, 90, 20, 80, 20, 3],
            [5, 160, 1, 5, 90, 20, 80, 20, 3],
            [4, 160, 1, 3, 90, 20, 80, 20, 3, 3, 3],

            // clear: the line after the break is below the area
            [4, 160, 1, 6, 90, 40, 80, 50, 1, 16, 1],

            // The initial containing block, a paragraph that does not inherit the wrapping context
            [0, 160, 1, 3, 30, 20, 100, 40, 1, 1, 1],
            [6, 160, 1, 3, 30, 20, 100, 200, 1, 1],

            // A word wider than the sides of the area moves below it (WPT css/css-exclusions/wrap-flow-002.html)
            [4, 160, 1, 2, 70, 100, 120, 50, 6, 3, 4, 16, 2, 2, 2, 4, 16, 2],

            // Several overlapping areas, an area outside of the container, an empty one
            [4, 160, 4, 1, 50, 20, 40, 40, 2, 150, 30, 30, 30, 6, 100, 60, 40, 20, 5, 30, 80, 60, 60, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 16, 1, 2, 3],
            [1, 20, 3, 1, 250, 20, 80, 80, 1, 40, 0, 0, 80, 3, 40, 20, 255, 255, 11, 11, 11, 1, 1],
        ];

        for (var i = 0; i < scenarios.Length; i++)
        {
            yield return ("exclusions-" + i.ToString(CultureInfo.InvariantCulture), scenarios[i]);
        }
    }
}
