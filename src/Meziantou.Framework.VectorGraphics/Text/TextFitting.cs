using System.Text;

namespace Meziantou.Framework.VectorGraphics;

/// <summary>Fits texts in the space a layout gives them: truncation with an ellipsis, and wrapping on several lines.</summary>
public static class TextFitting
{
    /// <summary>The ellipsis <see cref="Truncate"/> appends, <c>…</c> (U+2026).</summary>
    public const string Ellipsis = "…";

    /// <summary>Shortens a text by whole grapheme clusters and appends an ellipsis, so it fits a width.</summary>
    /// <param name="measurer">The measurer of the font that draws the text.</param>
    /// <param name="text">The text, on one line.</param>
    /// <param name="font">The font.</param>
    /// <param name="maxWidth">The available width.</param>
    /// <returns>The text when it fits, the shortened text, or <see langword="null"/> when not even the first character fits with the ellipsis.</returns>
    public static string? Truncate(ITextMeasurer measurer, string text, SceneFont font, double maxWidth)
    {
        ArgumentNullException.ThrowIfNull(measurer);
        ArgumentNullException.ThrowIfNull(text);
        if (measurer.Measure(text, font).Width <= maxWidth)
            return text;

        var boundaries = GetGraphemeClusterEnds(text);

        // The longest prefix that fits with the ellipsis, found by bisection
        var low = 0;
        var high = boundaries.Count - 1;
        string? best = null;
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            var candidate = string.Concat(text.AsSpan(0, boundaries[middle - 1]).TrimEnd(), Ellipsis);
            if (measurer.Measure(candidate, font).Width <= maxWidth)
            {
                best = candidate;
                low = middle;
            }
            else
            {
                high = middle - 1;
            }
        }

        return best;
    }

    /// <summary>
    /// Splits a text into lines that fit a width. The text is broken at the line break opportunities of the Unicode line
    /// breaking algorithm (UAX #14), and at its line feeds; a word wider than the width is broken between grapheme clusters.
    /// </summary>
    /// <param name="measurer">The measurer of the font that draws the text.</param>
    /// <param name="text">The text.</param>
    /// <param name="font">The font.</param>
    /// <param name="maxWidth">The available width. A value that is not positive and finite keeps every line of the text whole.</param>
    /// <returns>The lines, without their trailing spaces and line terminators. An empty text returns one empty line.</returns>
    public static IReadOnlyList<string> Wrap(ITextMeasurer measurer, string text, SceneFont font, double maxWidth)
    {
        ArgumentNullException.ThrowIfNull(measurer);
        ArgumentNullException.ThrowIfNull(text);

        // The ends of the segments of a paragraph: its break opportunities, the last one is its mandatory break
        var lines = new List<string>();
        var start = 0;
        var ends = new List<int>();
        foreach (var lineBreak in Unicode.EnumerateLineBreaks(text))
        {
            ends.Add(lineBreak.Index);
            if (lineBreak.IsMandatory)
            {
                WrapParagraph();
                lines.Add(TrimLine(text, start, lineBreak.Index));
                start = lineBreak.Index;
                ends.Clear();
            }
        }

        WrapParagraph();

        if (start < text.Length || lines.Count is 0)
        {
            lines.Add(TrimLine(text, start, text.Length));
        }

        return lines;

        // Adds the lines of the paragraph, except the last one, which starts at start
        void WrapParagraph()
        {
            var next = 0;
            while (next < ends.Count)
            {
                var fitting = FindLongest(ends, next);
                if (fitting < next)
                {
                    // A segment wider than a line is broken between grapheme clusters; its last piece starts the next line
                    BreakSegment(ends[next]);
                    fitting = FindLongest(ends, next + 1);
                }

                next = fitting + 1;
                if (next < ends.Count)
                {
                    lines.Add(TrimLine(text, start, ends[fitting]));
                    start = ends[fitting];
                }
            }
        }

        void BreakSegment(int segmentEnd)
        {
            var segmentStart = start;
            var clusterEnds = GetGraphemeClusterEnds(text[segmentStart..segmentEnd]);
            for (var i = 0; i < clusterEnds.Count; i++)
            {
                clusterEnds[i] += segmentStart;
            }

            // A line has at least one cluster, even when it does not fit
            var next = 0;
            while (true)
            {
                next = FindLongest(clusterEnds, next + 1) + 1;
                if (next >= clusterEnds.Count)
                    return;

                lines.Add(TrimLine(text, start, clusterEnds[next - 1]));
                start = clusterEnds[next - 1];
            }
        }

        // The index of the last end that fits on the line from an index, or the index before it when none fits. The step
        // doubles until an end does not fit, then a bisection finds the last one: the text that is measured stays
        // proportional to the line, whatever the length of the paragraph.
        int FindLongest(List<int> candidates, int first)
        {
            var low = first - 1;
            var high = candidates.Count;
            for (var step = 1; low + step < high; step *= 2)
            {
                if (!Fits(start, candidates[low + step]))
                {
                    high = low + step;
                    break;
                }

                low += step;
            }

            while (low + 1 < high)
            {
                var middle = low + ((high - low) / 2);
                if (Fits(start, candidates[middle]))
                {
                    low = middle;
                }
                else
                {
                    high = middle;
                }
            }

            return low;
        }

        bool Fits(int lineStart, int lineEnd)
        {
            if (!(maxWidth > 0) || !double.IsFinite(maxWidth))
                return true;

            // The metrics of Helvetica measure the line without a string of it
            if (measurer is AfmTextMeasurer afm)
                return afm.Measure(TrimLineSpan(text, lineStart, lineEnd), font).Width <= maxWidth;

            return measurer.Measure(TrimLine(text, lineStart, lineEnd), font).Width <= maxWidth;
        }
    }

    private static string TrimLine(string text, int start, int end) => TrimLineSpan(text, start, end).ToString();

    private static ReadOnlySpan<char> TrimLineSpan(string text, int start, int end) => text.AsSpan(start, end - start).TrimEnd(" \t\r\n\u000B\u000C\u0085\u2028\u2029");

    internal static List<int> GetGraphemeClusterEnds(string text)
    {
        // In ASCII, each character is a grapheme cluster, except CR LF
        if (Ascii.IsValid(text))
        {
            var asciiBoundaries = new List<int>(text.Length);
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] is '\r' && i + 1 < text.Length && text[i + 1] is '\n')
                {
                    i++;
                }

                asciiBoundaries.Add(i + 1);
            }

            return asciiBoundaries;
        }

        var boundaries = new List<int>();
        foreach (var range in Unicode.EnumerateGraphemeClusters(text))
        {
            boundaries.Add(range.End.GetOffset(text.Length));
        }

        return boundaries;
    }
}
