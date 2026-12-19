namespace Meziantou.Framework.Pdf;

/// <summary>The options of the replacement of text (<see cref="PdfPage.ReplaceText(string, string, PdfTextSearchOptions?, PdfTextReplaceOptions?)"/>).</summary>
public sealed class PdfTextReplaceOptions
{
    /// <summary>Gets the default options.</summary>
    public static PdfTextReplaceOptions Default { get; } = new();

    /// <summary>Gets where the text that follows a replacement goes. The default is <see cref="PdfTextReplacementFit.KeepPosition"/>.</summary>
    public PdfTextReplacementFit Fit { get; init; }

    /// <summary>
    /// Gets the font of the replacements that the font of the replaced text cannot show, or <see langword="null"/> (the
    /// default) to leave these matches as they are. An embedded font (<see cref="PdfFont.Load(string, int)"/>) can show any
    /// character it has; a standard font shows the characters of <c>WinAnsiEncoding</c>.
    /// </summary>
    public PdfFont? FallbackFont { get; init; }
}
