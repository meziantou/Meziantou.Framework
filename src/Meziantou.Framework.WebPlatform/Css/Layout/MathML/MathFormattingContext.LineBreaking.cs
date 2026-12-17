using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.Css.Layout;

/// <summary>
/// The line breaking of the formulas (https://w3c.github.io/mathml/#presm_linebreaking). MathML Core does not have it and the
/// browsers do not break the formulas, so it is opt-in: the automatic line breaks need <c>overflow="linebreak"</c> on the
/// <c>math</c> element, the forced ones <c>linebreak="newline"</c> on an <c>mo</c> or an <c>mspace</c>.
/// </summary>
internal static class MathLineBreaking
{
    /// <summary>Whether the lines of a row may be broken: the row of the <c>math</c> element, or an mrow that is its whole content.</summary>
    public static bool CanBreak(ContainerBox box, MathOperatorCache cache) => GetRoot(box, cache) is not null;

    /// <summary>Whether the row is broken when it is wider than the available space.</summary>
    public static bool IsAutomatic(ContainerBox box, MathOperatorCache cache) => HasValue(GetRoot(box, cache)!.Element!, "overflow", "linebreak");

    /// <summary>Whether a child of a row forces a line break.</summary>
    public static bool IsForced(ContainerBox child, ContainerBox? core) => GetOwner(child, core) is { } owner && HasValue(owner, "linebreak", "newline");

    /// <summary>Whether a child of a row is an operator around which the row may be broken: an infix operator without <c>linebreak="nobreak"</c>.</summary>
    public static bool IsOpportunity(ContainerBox? core, in MathOperatorProperties properties)
        => core is { Element: { } element } && properties.Form == MathOperatorForm.Infix && !HasValue(element, "linebreak", "nobreak");

    /// <summary>Whether the line break of a child of a row is after it: <c>linebreakstyle="after"</c>, by default for the separators; an mspace is the end of its line.</summary>
    public static bool IsAfter(ContainerBox? core)
    {
        if (core is not { Element: { } element })
            return true;

        return element.GetAttributeValue("linebreakstyle") is { } style
            ? InfraAscii.EqualsIgnoreAsciiCase(style, "after")
            : MathLayoutBoxes.GetTokenText(core) is "," or ";";
    }

    private static Element? GetOwner(ContainerBox child, ContainerBox? core) => core?.Element ?? (MathLayoutBoxes.GetKind(child) == MathBoxKind.Space ? child.Element : null);

    private static bool HasValue(Element element, string attribute, string value) => element.GetAttributeValue(attribute) is { } text && InfraAscii.EqualsIgnoreAsciiCase(text, value);

    private static ContainerBox? GetRoot(ContainerBox box, MathOperatorCache cache)
    {
        // The walked rows have the same root
        var path = cache.LineBreakingRootPath;
        path.Clear();
        ContainerBox? root = null;
        while (MathLayoutBoxes.GetKind(box) == MathBoxKind.Row)
        {
            if (cache.TryGetLineBreakingRoot(box, out root))
                break;

            path.Add(box);
            if (box is { IsAnonymous: false, Element.LocalName: "math" })
            {
                root = box;
                break;
            }

            // (an embellished operator is not broken: its layout depends on its stretch size constraint)
            if (box.Parent is not { } parent || MathLayoutBoxes.CountInFlowChildren(parent) != 1 || MathLayoutBoxes.GetCoreOperator(box, cache) is not null)
                break;

            box = parent;
        }

        foreach (var item in path)
        {
            cache.SetLineBreakingRoot(item, root);
        }

        return root;
    }
}

// The layout of a row broken into lines
internal sealed partial class MathFormattingContext
{
    /// <summary>
    /// Breaks a measured row into lines, greedily at the last opportunity that fits. The lines are start-aligned, their baselines
    /// are separated by their line-ascents and line-descents and by the MathLeading of the font; the baseline of the row is
    /// the one of its first line. Returns false, without changing the content, when the row has a single line.
    /// </summary>
    private static bool TryLayoutLines(LayoutContext context, ContainerBox box, MathContent content, bool addSpace, double available)
    {
        var children = content.Children;
        var isAutomatic = MathLineBreaking.IsAutomatic(box, context.MathOperators) && !double.IsPositiveInfinity(available);
        var lines = new List<(int Start, double InlineSize)>();
        var placements = new List<MathPlacement>(children.Length);
        var lineStart = 0;
        var opportunity = -1;
        double sizeAtOpportunity = 0;
        double inlineOffset = 0;
        double previousItalicCorrection = 0;
        for (var i = 0; i < children.Length; i++)
        {
            ref var child = ref children[i];
            var isForced = MathLineBreaking.IsForced(child.Box, child.Core);
            var isOpportunity = isForced || MathLineBreaking.IsOpportunity(child.Core, child.Operator);
            var isAfter = isOpportunity && MathLineBreaking.IsAfter(child.Core);
            if (isOpportunity && !isAfter && i > lineStart)
            {
                if (isForced)
                {
                    StartLine(i, inlineOffset + previousItalicCorrection);
                }
                else
                {
                    (opportunity, sizeAtOpportunity) = (i, inlineOffset + previousItalicCorrection);
                }
            }

            if (!child.IsSlanted)
            {
                inlineOffset += previousItalicCorrection;
            }

            // The spacing of an operator is removed at the start of a line and at its end
            var hasSpace = child.IsEmbellishedOperator && addSpace;
            if (hasSpace && (i > lineStart || lineStart == 0))
            {
                inlineOffset += child.Operator.LSpace;
            }

            placements.Add(new MathPlacement(i, inlineOffset, 0));
            inlineOffset += child.InlineSize;
            previousItalicCorrection = child.IsSlanted ? child.ItalicCorrection : 0;
            var lineSize = inlineOffset + previousItalicCorrection;
            if (isAutomatic && lineSize > available && opportunity > lineStart)
            {
                // The children after the opportunity are placed again, on the next line
                var next = opportunity;
                StartLine(next, sizeAtOpportunity);
                placements.RemoveRange(next, placements.Count - next);
                i = next - 1;
                continue;
            }

            if (hasSpace)
            {
                inlineOffset += child.Operator.RSpace;
            }

            if (isAfter && i + 1 < children.Length)
            {
                if (isForced)
                {
                    StartLine(i + 1, lineSize);
                }
                else
                {
                    (opportunity, sizeAtOpportunity) = (i + 1, lineSize);
                }
            }
        }

        if (lines.Count == 0)
            return false;

        lines.Add((lineStart, inlineOffset + previousItalicCorrection));
        var leading = MathFontParameters.Get(box.Style).MathLeading;
        double baseline = 0;
        double previousDescent = 0;
        for (var l = 0; l < lines.Count; l++)
        {
            var start = lines[l].Start;
            var end = l + 1 < lines.Count ? lines[l + 1].Start : children.Length;
            double ascent = 0;
            double descent = 0;
            for (var i = start; i < end; i++)
            {
                ascent = i == start ? children[i].Ascent : Math.Max(ascent, children[i].Ascent);
                descent = i == start ? children[i].Descent : Math.Max(descent, children[i].Descent);
            }

            if (l > 0)
            {
                baseline += previousDescent + leading + ascent;
            }

            previousDescent = descent;
            content.InlineSize = Math.Max(content.InlineSize, lines[l].InlineSize);
            for (var i = start; i < end; i++)
            {
                content.Placements.Add(placements[i] with { BaselineOffset = baseline });
            }
        }

        ComputeBlockMetrics(content);
        return true;

        void StartLine(int start, double previousSize)
        {
            lines.Add((lineStart, previousSize));
            lineStart = start;
            opportunity = -1;
            inlineOffset = 0;
            previousItalicCorrection = 0;
        }
    }
}
