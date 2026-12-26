using System.Text;

namespace Meziantou.Framework.Diagrams.Rendering;

/// <summary>A label laid out in lines of runs, measured with the text measurer of the diagram.</summary>
internal sealed class TextBlock
{
    private const double LineSpacing = 1.2;

    // The number of characters from which a text is measured in parts
    private const int LongText = 256;

    private TextBlock(List<List<TextRun>> lines, double fontSize, ITextMeasurer measurer)
    {
        Lines = lines;
        FontSize = fontSize;
        Measurer = measurer;
        var metrics = measurer.Measure("x", new SceneFont(fontSize));
        Ascent = metrics.Ascent;
        Descent = metrics.Descent;
        LineHeight = Math.Max(metrics.Height, fontSize * LineSpacing);
        LineWidths = new List<double>(lines.Count);
        foreach (var line in lines)
        {
            LineWidths.Add(MeasureLine(line));
        }

        Width = LineWidths.Count is 0 ? 0 : LineWidths.Max();
        Height = lines.Count * LineHeight;
    }

    public List<List<TextRun>> Lines { get; }

    public List<double> LineWidths { get; }

    public double FontSize { get; }

    public ITextMeasurer Measurer { get; }

    public double Ascent { get; }

    public double Descent { get; }

    public double LineHeight { get; }

    public double Width { get; }

    public double Height { get; }

    public bool IsEmpty => Lines.All(line => line.All(run => run.Text.Length is 0));

    /// <summary>Gets the text of the block, the lines separated by line feeds.</summary>
    public string PlainText => string.Join('\n', Lines.Select(line => string.Concat(line.Select(run => run.Text))));

    public static TextBlock Empty(ITextMeasurer measurer, double fontSize) => new([], fontSize, measurer);

    /// <summary>Lays a text out.</summary>
    /// <param name="text">The text.</param>
    /// <param name="measurer">The measurer.</param>
    /// <param name="fontSize">The size of the font.</param>
    /// <param name="bold">Whether the text is bold, before the markdown emphasis.</param>
    /// <param name="italic">Whether the text is italic, before the markdown emphasis.</param>
    /// <param name="maxWidth">The width at which the text wraps, or <see langword="null"/> to wrap only the markdown at the line feeds.</param>
    public static TextBlock Create(DiagramText? text, ITextMeasurer measurer, double fontSize, bool bold = false, bool italic = false, double? maxWidth = null)
    {
        if (text is null || text.IsEmpty)
            return Empty(measurer, fontSize);

        var runs = text.Format is DiagramTextFormat.Markdown ? ParseMarkdown(text.Text, bold, italic) : [new TextRun(text.Text, bold, italic)];
        var lines = Wrap(runs, measurer, fontSize, maxWidth is > 0 && double.IsFinite(maxWidth.Value) ? maxWidth.Value : double.PositiveInfinity);
        return new TextBlock(lines, fontSize, measurer);
    }

    /// <summary>Draws the block centered on a point.</summary>
    public void Draw(SceneGroup group, double centerX, double centerY, SceneColor color, SceneTextAnchor anchor = SceneTextAnchor.Middle)
    {
        var top = centerY - (Height / 2);
        for (var i = 0; i < Lines.Count; i++)
        {
            var line = Lines[i];
            var baseline = top + (i * LineHeight) + ((LineHeight - Ascent - Descent) / 2) + Ascent;
            var lineWidth = LineWidths[i];
            var x = anchor switch
            {
                SceneTextAnchor.Start => centerX - (Width / 2),
                SceneTextAnchor.End => centerX + (Width / 2),
                _ => centerX,
            };

            if (line.Count == 1)
            {
                if (line[0].Text.Length > 0)
                {
                    group.Add(new SceneText(x, baseline, line[0].Text, Font(line[0]), color) { Anchor = anchor, MeasuredWidth = lineWidth });
                }

                continue;
            }

            // A line of several styles is one text whose spans have the styles: the renderers draw the spans one after
            // the other, as MeasureLine measures them
            var spans = line.Where(run => run.Text.Length > 0).Select(run => new SceneTextSpan(run.Text) { Font = run.Bold || run.Italic ? Font(run) : null }).ToList();
            if (spans.Count > 0)
            {
                group.Add(new SceneText(x, baseline, spans, new SceneFont(FontSize), color) { Anchor = anchor, MeasuredWidth = lineWidth });
            }
        }
    }

    private SceneFont Font(TextRun run) => new(FontSize, run.Bold ? SceneFont.BoldWeight : SceneFont.NormalWeight, run.Italic);

    private double MeasureLine(List<TextRun> line)
    {
        var width = 0.0;
        foreach (var run in line)
        {
            if (run.Text.Length > 0)
            {
                width += Measurer.Measure(run.Text, Font(run)).Width;
            }
        }

        return width;
    }

    /// <summary>
    /// Splits markdown into runs: a text between <c>**</c> or <c>__</c> is bold, between <c>*</c> or <c>_</c> italic, and a
    /// backslash escapes the next character. As in CommonMark, a delimiter opens before a character that is not a space, and
    /// closes after one; a delimiter without its counterpart is text.
    /// </summary>
    internal static List<TextRun> ParseMarkdown(string text, bool bold, bool italic)
    {
        var delimiters = FindDelimiters(text);
        var runs = new List<TextRun>();
        var builder = new StringBuilder();
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (IsEscape(text, i))
            {
                builder.Append(text[i + 1]);
                i++;
            }
            else if (delimiters.TryGetValue(i, out var length))
            {
                Flush();
                if (length is 2)
                {
                    bold = !bold;
                    i++;
                }
                else
                {
                    italic = !italic;
                }
            }
            else
            {
                builder.Append(c);
            }
        }

        Flush();
        return runs;

        void Flush()
        {
            if (builder.Length > 0)
            {
                runs.Add(new TextRun(builder.ToString(), bold, italic));
                builder.Clear();
            }
        }
    }

    private static bool IsEscape(string text, int index) => text[index] is '\\' && index + 1 < text.Length && text[index + 1] is '*' or '_' or '\\';

    /// <summary>Returns the position and the length, 1 or 2, of the delimiters that have a counterpart.</summary>
    private static Dictionary<int, int> FindDelimiters(string text)
    {
        var result = new Dictionary<int, int>();

        // The delimiters that wait for their counterpart, with the start of the sequence they are in, by character and length
        var openings = new Stack<(int Index, int Sequence)>[4];
        for (var i = 0; i < openings.Length; i++)
        {
            openings[i] = new();
        }

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (IsEscape(text, i))
            {
                i++;
                continue;
            }

            if (c is not ('*' or '_'))
                continue;

            var sequence = i;
            var end = i + 1;
            while (end < text.Length && text[end] == c)
            {
                end++;
            }

            var before = sequence > 0 ? text[sequence - 1] : ' ';
            var after = end < text.Length ? text[end] : ' ';

            // An underscore inside a word is a character, as in snake_case
            var canOpen = !char.IsWhiteSpace(after) && !(c is '_' && char.IsLetterOrDigit(before));
            var canClose = !char.IsWhiteSpace(before) && !(c is '_' && char.IsLetterOrDigit(after));
            for (var index = sequence; index < end;)
            {
                var length = Math.Min(2, end - index);
                var opening = openings[(c is '*' ? 0 : 2) + length - 1];
                if (canClose && opening.TryPeek(out var start) && start.Sequence != sequence)
                {
                    opening.Pop();
                    result[start.Index] = length;
                    result[index] = length;
                }
                else if (canOpen)
                {
                    opening.Push((index, sequence));
                }

                index += length;
            }

            i = end - 1;
        }

        return result;
    }

    /// <summary>Breaks runs into lines at the line feeds, and at the line break opportunities of Unicode where a line is wider than the width.</summary>
    private static List<List<TextRun>> Wrap(List<TextRun> runs, ITextMeasurer measurer, double fontSize, double maxWidth)
    {
        if (runs is [var singleRun] && IsSingleLine(singleRun, measurer, fontSize, maxWidth))
            return [[singleRun with { Text = singleRun.Text.TrimEnd(' ') }]];

        var text = string.Concat(runs.Select(run => run.Text));
        var runStarts = new int[runs.Count];
        for (int i = 0, offset = 0; i < runs.Count; i++)
        {
            runStarts[i] = offset;
            offset += runs[i].Text.Length;
        }

        var lines = new List<List<TextRun>>();
        var start = 0;
        var lastFit = -1;
        foreach (var lineBreak in Unicode.EnumerateLineBreaks(text))
        {
            var end = lineBreak.Index;
            if (Fits(start, end))
            {
                lastFit = end;
            }
            else
            {
                if (lastFit > start)
                {
                    lines.Add(Slice(start, lastFit));
                    start = lastFit;
                }

                while (!Fits(start, end))
                {
                    var cut = LongestFittingPrefix(start, end);
                    if (cut == end)
                        break;

                    lines.Add(Slice(start, cut));
                    start = cut;
                }

                lastFit = end;
            }

            if (lineBreak.IsMandatory)
            {
                lines.Add(Slice(start, end));
                start = end;
                lastFit = -1;
            }
        }

        if (start < text.Length || lines.Count is 0)
        {
            lines.Add(Slice(start, text.Length));
        }

        return lines;

        bool Fits(int lineStart, int lineEnd)
        {
            if (double.IsPositiveInfinity(maxWidth))
                return true;

            var width = 0.0;
            lineEnd = TrimEnd(lineStart, lineEnd);
            for (var i = FindRun(lineStart); i < runs.Count && runStarts[i] < lineEnd; i++)
            {
                var run = runs[i];
                var from = Math.Max(runStarts[i], lineStart);
                var to = Math.Min(runStarts[i] + run.Text.Length, lineEnd);
                if (from >= to)
                    continue;

                // The start of a long text is enough to know that it is too wide, so the rest of a long word is not measured
                // again for each of its lines
                var font = new SceneFont(fontSize, run.Bold ? SceneFont.BoldWeight : SceneFont.NormalWeight, run.Italic);
                for (var length = LongText; length < to - from; length *= 2)
                {
                    var cut = char.IsLowSurrogate(text[from + length]) ? from + length + 1 : from + length;
                    if (width + measurer.Measure(text[from..cut], font).Width > 2 * maxWidth)
                        return false;
                }

                width += measurer.Measure(text[from..to], font).Width;
                if (width > 2 * maxWidth)
                    return false;
            }

            return width <= maxWidth;
        }

        int LongestFittingPrefix(int lineStart, int lineEnd)
        {
            for (var length = LongText; ; length *= 2)
            {
                var isWhole = lineEnd - lineStart <= length;
                var segment = text.Substring(lineStart, isWhole ? lineEnd - lineStart : length);
                var result = -1;
                var isFound = false;
                foreach (var range in Unicode.EnumerateGraphemeClusters(segment))
                {
                    // The last cluster of a part of the text can go on after the part
                    var clusterEnd = range.End.GetOffset(segment.Length);
                    if (!isWhole && clusterEnd == segment.Length)
                        break;

                    if (result >= 0 && !Fits(lineStart, lineStart + clusterEnd))
                    {
                        isFound = true;
                        break;
                    }

                    result = lineStart + clusterEnd;
                }

                if (isFound)
                    return result;

                if (isWhole)
                    return result < 0 ? lineEnd : result;
            }
        }

        // The spaces and line terminators at the end of a line are not drawn
        int TrimEnd(int sliceStart, int sliceEnd)
        {
            while (sliceEnd > sliceStart && IsTrimmed(text[sliceEnd - 1]))
            {
                sliceEnd--;
            }

            return sliceEnd;
        }

        // Returns the run that holds a character
        int FindRun(int index)
        {
            var found = Array.BinarySearch(runStarts, index);
            return found >= 0 ? found : Math.Max(0, ~found - 1);
        }

        List<TextRun> Slice(int sliceStart, int sliceEnd)
        {
            sliceEnd = TrimEnd(sliceStart, sliceEnd);
            var result = new List<TextRun>();
            for (var i = FindRun(sliceStart); i < runs.Count && runStarts[i] < sliceEnd; i++)
            {
                var runStart = runStarts[i];
                var runEnd = runStart + runs[i].Text.Length;
                var from = Math.Max(runStart, sliceStart);
                var to = Math.Min(runEnd, sliceEnd);
                if (from < to)
                {
                    result.Add(runs[i] with { Text = text[from..to] });
                }
            }

            if (result.Count is 0)
            {
                result.Add(new TextRun(string.Empty, Bold: false, Italic: false));
            }

            return result;
        }
    }

    /// <summary>
    /// Gets a value that indicates whether a run is a line without looking for its line breaks, which is the case of most labels:
    /// it has no line terminator, and it fits in the width. A start of a printable ASCII text is never wider than the text, so no
    /// break is needed before its end.
    /// </summary>
    private static bool IsSingleLine(TextRun run, ITextMeasurer measurer, double fontSize, double maxWidth)
    {
        var text = run.Text;
        if (text.Length is 0 or > LongText || text.AsSpan().ContainsAnyExceptInRange(' ', '~') || text.AsSpan().Trim(' ').IsEmpty)
            return false;

        if (double.IsPositiveInfinity(maxWidth))
            return true;

        var font = new SceneFont(fontSize, run.Bold ? SceneFont.BoldWeight : SceneFont.NormalWeight, run.Italic);
        return measurer.Measure(text.TrimEnd(' '), font).Width <= maxWidth;
    }

    private static bool IsTrimmed(char c) => c is ' ' or '\t' or '\r' or '\n' or '\u000B' or '\u000C' or '\u0085' or '\u2028' or '\u2029';
}
