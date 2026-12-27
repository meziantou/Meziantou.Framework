using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

public static partial class WebPlatformFuzzTargets
{
    /// <summary>
    /// Builds the boxes of nested elements whose <c>::before</c> has the text <c>counters(x, separator) prefix</c>: each text is the
    /// start of the text without limits, cut at the limit of a text and at the limit of the texts of a layout. The input is the
    /// number of elements, the lengths of the separator (in tens of characters) and of the string after the counters (in hundreds of characters), and
    /// flags: whether the separator is made of surrogate pairs, and whether the counters use a style with long symbols.
    /// </summary>
    [FuzzTarget("webplatform-generated-text")]
    [FuzzSeedSource(nameof(GetGeneratedTextSeeds))]
    public static void GeneratedText(byte depth, byte separatorLength, byte suffixLength, byte flags)
    {
        var separator = (flags & 1) != 0 ? string.Concat(Enumerable.Repeat("\U0001F600", separatorLength * 5)) : new string('s', separatorLength * 10);
        var symbol = (flags & 2) != 0 ? new string('y', 500) : "y";
        var suffix = new string('z', suffixLength * 100);
        using var context = new BrowsingContext(new BrowsingContextOptions { TimeProvider = FrozenTimeProvider.Instance });
        var document = context.Navigate("https://example.com/", _ => "<!DOCTYPE html><style>@counter-style long { system: cyclic; symbols: " + symbol + " } div { counter-reset: x 1 } div::before { content: counters(x, '" + separator + "', long) '" + suffix + "' }</style>" + string.Concat(Enumerable.Repeat("<div>", depth)));
        var tree = BoxTree.Build(document);

        var counters = new StringBuilder();
        var count = 0;
        long used = 0;
        for (ContainerBox? container = tree.Viewport; container is not null; container = ContainerBox.GetNextContainerInTreeOrder(container, tree.Viewport!, skipDescendants: false))
        {
            foreach (var child in container.Children)
            {
                if (child is not TextRun { Kind: TextRunKind.Generated } run)
                    continue;

                // (the counters are not longer than what can be shown)
                if (counters.Length <= GeneratedTextBudget.MaxLength)
                {
                    counters.Append(count > 0 ? separator : "").Append(symbol);
                }

                count++;
                var expected = counters + suffix;
                var length = (int)Math.Min(expected.Length, Math.Min(GeneratedTextBudget.MaxLength, GeneratedTextBudget.FreeLength + Math.Max(0, GeneratedTextBudget.MaxTotalLength - used)));
                if (length < expected.Length && length > 0 && char.IsHighSurrogate(expected[length - 1]))
                {
                    length--;
                }

                FuzzAssert.True(run.Text.SequenceEqual(expected.AsSpan(0, length)), $"The generated text {count} has {run.Text.Length} characters instead of the first {length} ones of its text");
                used += Math.Max(0, length - GeneratedTextBudget.FreeLength);
            }
        }

        FuzzAssert.Equal((int)depth, count, "Each element has a generated text");
        FuzzAssert.Equal(used, (long)tree.GeneratedTextLength, "The length of the generated texts of the tree");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetGeneratedTextSeeds()
    {
        yield return ("short", [5, 1, 0, 0]);
        yield return ("emoji", [120, 100, 1, 1]);
        yield return ("long-separator", [200, 100, 0, 0]);
        yield return ("long-symbols", [255, 0, 10, 2]);
        yield return ("long-suffix", [60, 1, 255, 3]);
    }
}
