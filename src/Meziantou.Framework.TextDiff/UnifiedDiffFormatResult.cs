namespace Meziantou.Framework;

/// <summary>The text written by <see cref="UnifiedDiffFormatter.Format"/>, and what it does not show.</summary>
public sealed class UnifiedDiffFormatResult
{
    internal UnifiedDiffFormatResult(string text, int lineCount, int hiddenChangeCount, bool hasTrailingWhitespaceOnlyChanges)
    {
        Text = text;
        LineCount = lineCount;
        HiddenChangeCount = hiddenChangeCount;
        HasTrailingWhitespaceOnlyChanges = hasTrailingWhitespaceOnlyChanges;
    }

    /// <summary>Gets the formatted diff. Each line ends with <see cref="UnifiedDiffFormatOptions.NewLine"/>. It is empty when no line is written.</summary>
    public string Text { get; }

    /// <summary>Gets the number of lines of <see cref="Text"/>. Use it to share a number of lines between several diffs.</summary>
    public int LineCount { get; }

    /// <summary>
    /// Gets the number of deleted and inserted lines that are not written, because of <see cref="UnifiedDiffFormatOptions.MaxLines"/>.
    /// It is 0 when only lines of context are missing.
    /// </summary>
    public int HiddenChangeCount { get; }

    /// <summary>
    /// Gets a value indicating whether a deleted and an inserted line of <see cref="Text"/> only differ by the white space at
    /// their end, which a reader does not see.
    /// </summary>
    public bool HasTrailingWhitespaceOnlyChanges { get; }

    /// <summary>Returns <see cref="Text"/>.</summary>
    public override string ToString() => Text;
}
