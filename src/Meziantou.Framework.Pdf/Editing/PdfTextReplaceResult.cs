namespace Meziantou.Framework.Pdf;

/// <summary>What the replacement or the deletion of text (<see cref="PdfPage.ReplaceText(string, string, PdfTextSearchOptions?, PdfTextReplaceOptions?)"/>) changed.</summary>
public sealed class PdfTextReplaceResult
{
    internal PdfTextReplaceResult(IReadOnlyList<PdfTextMatch> replaced, IReadOnlyList<PdfSkippedTextMatch> skipped)
    {
        ReplacedMatches = replaced;
        SkippedMatches = skipped;
    }

    /// <summary>Gets the matches that were replaced, in the order of the pages. Their glyphs and boxes are those of the pages before the change.</summary>
    public IReadOnlyList<PdfTextMatch> ReplacedMatches { get; }

    /// <summary>Gets the matches that were left as they are, with the reason.</summary>
    public IReadOnlyList<PdfSkippedTextMatch> SkippedMatches { get; }

    /// <summary>Gets the number of matches that were replaced.</summary>
    public int ReplacedCount => ReplacedMatches.Count;
}
