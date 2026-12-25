namespace Meziantou.Framework.Pdf.Layout;

/// <summary>
/// The lines of the paragraphs of a document for each width they were laid out in. A paragraph is laid out several times:
/// by each pass of a document with a table of contents, to measure what follows a heading, and in the parts of a table row
/// split between pages. Its lines depend only on its width.
/// </summary>
internal sealed class ParagraphLines
{
    private readonly Dictionary<ParagraphBlock, List<(double Width, List<FlowLine> Lines)>> _lines = new(ReferenceEqualityComparer.Instance);

    public List<FlowLine> GetLines(ParagraphBlock paragraph, double width, Func<List<FlowLine>> layOut)
    {
        if (!_lines.TryGetValue(paragraph, out var widths))
        {
            widths = [];
            _lines.Add(paragraph, widths);
        }

        foreach (var (lineWidth, cached) in widths)
        {
            if (lineWidth == width)
                return cached;
        }

        var lines = layOut();
        widths.Add((width, lines));
        return lines;
    }
}
