namespace Meziantou.Framework.Pdf;

/// <summary>A match that the replacement of text left as it is (<see cref="PdfTextReplaceResult.SkippedMatches"/>).</summary>
public sealed class PdfSkippedTextMatch
{
    internal PdfSkippedTextMatch(PdfTextMatch match, PdfTextReplaceFailureKind reason)
    {
        Match = match;
        Reason = reason;
    }

    /// <summary>Gets the match.</summary>
    public PdfTextMatch Match { get; }

    /// <summary>Gets why the match was left as it is.</summary>
    public PdfTextReplaceFailureKind Reason { get; }

    /// <inheritdoc/>
    public override string ToString() => $"{Match.Text}: {Reason}";
}
