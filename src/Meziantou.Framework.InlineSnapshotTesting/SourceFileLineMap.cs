using Microsoft.CodeAnalysis.Text;

namespace Meziantou.Framework.InlineSnapshotTesting;

/// <summary>Converts the positions of the file that was compiled to the ones of the current file.</summary>
/// <param name="Accuracy">How much the positions can be trusted.</param>
/// <param name="Edits">The edits that turned the compiled file into the current one, the oldest first.</param>
internal sealed record SourceFileLineMap(SourceFileLineMapAccuracy Accuracy, IReadOnlyList<SourceFileEdit> Edits)
{
    public static SourceFileLineMap Unknown { get; } = new(SourceFileLineMapAccuracy.Unknown, []);

    public static SourceFileLineMap Unchanged { get; } = new(SourceFileLineMapAccuracy.Assumed, []);

    /// <summary>
    /// Returns the zero-based lines of the current file that may hold a token of a line of the compiled file. There are
    /// several ones when an edit split the line. The result is <see langword="null"/> when the whole line was replaced.
    /// </summary>
    public (int First, int Last)? MapLine(int line)
    {
        if (line < 0)
            return null;

        var start = new LinePosition(line, 0);
        var end = new LinePosition(line, int.MaxValue);
        foreach (var edit in Edits)
        {
            start = edit.MapStart(start);
            end = edit.MapEnd(end);
            if (start > end)
                return null;
        }

        return (start.Line, end.Line);
    }

    /// <summary>Returns the position in the current file, or <see langword="null"/> when the text at this position was replaced.</summary>
    public LinePosition? MapPosition(LinePosition position)
    {
        foreach (var edit in Edits)
        {
            if (edit.Map(position) is not { } mapped)
                return null;

            position = mapped;
        }

        return position;
    }
}
