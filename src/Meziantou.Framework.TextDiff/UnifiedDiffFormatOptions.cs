namespace Meziantou.Framework;

/// <summary>Options of <see cref="UnifiedDiffFormatter.Format"/>.</summary>
/// <remarks>The number of unchanged lines around each change is an option of the diff: <see cref="UnifiedDiffOptions.ContextLines"/>.</remarks>
public sealed class UnifiedDiffFormatOptions
{
    /// <summary>Gets or sets the text written at the start of each line. Defaults to an empty string.</summary>
    public string Indentation { get; set; } = "";

    /// <summary>Gets or sets the text written at the end of each line. Defaults to <see cref="Environment.NewLine"/>.</summary>
    public string NewLine { get; set; } = Environment.NewLine;

    /// <summary>Gets or sets a value indicating whether to write the <c>---</c> and <c>+++</c> lines. Defaults to <see langword="true"/>.</summary>
    public bool IncludeFileNames { get; set; } = true;

    /// <summary>Gets or sets the maximum number of lines to write, or <see langword="null"/>, the default, for no limit.</summary>
    /// <remarks>
    /// Every line counts, including the file names and the <c>@@</c> lines. These lines are written only when a line of the
    /// hunk can follow them. <see cref="UnifiedDiffFormatResult.HiddenChangeCount"/> tells whether changes are missing.
    /// </remarks>
    public int? MaxLines { get; set; }

    /// <summary>
    /// Gets or sets the maximum number of characters of a line, or <see langword="null"/>, the default, for no limit. The
    /// indentation, the prefix of the line and the ellipses are not counted.
    /// </summary>
    /// <remarks>
    /// An ellipsis (<c>…</c>) replaces the text that is not shown. The deleted and inserted lines at the same place in a
    /// change are cut shortly before their first difference, so that it is visible. A surrogate pair is not split. The file
    /// names and the <c>@@</c> lines are not cut.
    /// </remarks>
    public int? MaxLineLength { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether to replace the control characters from U+0000 to U+001F and U+007F, except
    /// the tab, with their visible pictures (U+2400 to U+2421), such as <c>␀</c>. Defaults to <see langword="false"/>.
    /// </summary>
    /// <remarks>
    /// These characters are invisible, and a terminal may interpret them. The <c>"\r"</c> of a line that ends with
    /// <c>"\r\n"</c> is part of the line, so it is replaced too.
    /// </remarks>
    public bool EscapeControlCharacters { get; set; }
}
