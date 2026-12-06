namespace Meziantou.Framework.Pdf;

/// <summary>
/// The options of the text search (<see cref="PdfPage.FindText(string, PdfTextSearchOptions?)"/>,
/// <see cref="PdfDocument.FindText(string, PdfTextSearchOptions?)"/>) and of the redaction of text
/// (<see cref="PdfPage.RedactText(string, PdfTextSearchOptions?, PdfRedactionOptions?)"/>).
/// </summary>
/// <remarks>
/// The text searched is the text of the page (<see cref="PdfPage.ExtractTextLayout(PdfTextExtractionOptions?)"/>) where each
/// run of white space, the line breaks included, is one space (U+0020), and without the soft hyphens (U+00AD).
/// </remarks>
public sealed class PdfTextSearchOptions
{
    /// <summary>Gets the default options: a case-sensitive search, ligatures expanded, hyphenated words joined.</summary>
    public static PdfTextSearchOptions Default { get; } = new();

    /// <summary>
    /// Gets a value indicating whether the case is ignored when searching a string, with the simple case mapping of
    /// Unicode, which does not depend on the culture (<see cref="StringComparison.OrdinalIgnoreCase"/>). The default is
    /// <see langword="false"/>. A regular expression is not affected: use <see cref="System.Text.RegularExpressions.RegexOptions.IgnoreCase"/>.
    /// </summary>
    public bool IgnoreCase { get; init; }

    /// <summary>
    /// Gets a value indicating whether a match of a string must start and end at the boundaries of words: the characters
    /// before and after it are not letters, digits, marks or connector punctuation (such as <c>_</c>). The default is
    /// <see langword="false"/>. A regular expression is not affected: use <c>\b</c>.
    /// </summary>
    public bool WholeWord { get; init; }

    /// <summary>
    /// Gets a value indicating whether the diacritics are ignored: the characters are decomposed (canonical decomposition of
    /// Unicode, computed without the globalization libraries of the system) and their nonspacing marks removed, in the text
    /// of the page and in the string searched, so that "resume" finds "résumé". A regular expression runs on the text
    /// without its marks. The default is <see langword="false"/>.
    /// </summary>
    public bool IgnoreDiacritics { get; init; }

    /// <summary>
    /// Gets a value indicating whether a word cut by a hyphen at the end of a line is joined: when a line ends with a
    /// hyphen (U+002D, U+2010 or a soft hyphen U+00AD) that follows a letter, and the next line starts with a letter,
    /// the hyphen and the line break are not part of the text searched, so that "example" finds "exam-" followed by "ple"
    /// on the next line. A match that joins them includes the hyphen. The default is <see langword="true"/>; a compound word cut
    /// at its hyphen ("self-" and "contained") is then searched without it ("selfcontained").
    /// </summary>
    public bool JoinHyphenatedWords { get; init; } = true;

    /// <summary>
    /// Gets a value indicating whether the Latin ligatures (U+FB00 to U+FB06) are replaced by their letters, so that
    /// "office" finds a word shown with the glyph <c>ﬃ</c> (see <see cref="PdfTextExtractionOptions.ExpandLigatures"/>). A
    /// match that covers a part of a ligature includes the whole glyph. The default is <see langword="true"/>.
    /// </summary>
    public bool ExpandLigatures { get; init; } = true;

    /// <summary>
    /// Gets the order of the lines of the text searched (see <see cref="PdfTextExtractionOptions.ReadingOrder"/>): a match
    /// spans two lines when they follow each other in this order. The default is <see cref="PdfTextReadingOrder.Content"/>.
    /// </summary>
    public PdfTextReadingOrder ReadingOrder { get; init; }
}
