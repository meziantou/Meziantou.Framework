using System.Text.RegularExpressions;
using Meziantou.Framework.Pdf.Redaction;

namespace Meziantou.Framework.Pdf;

public sealed partial class PdfPage
{
    /// <summary>
    /// Finds the occurrences of a string in the text of the page. A match can span several words and lines: a line break
    /// is a space.
    /// </summary>
    /// <param name="text">The string to find. Its white space is one space, as in the text of the page.</param>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="PdfTextSearchOptions.Default"/>.</param>
    /// <returns>The matches, in the order of the text; they do not overlap. The text of the page is extracted when the enumeration starts.</returns>
    /// <remarks>
    /// The text searched is the text of <see cref="ExtractTextLayout(PdfTextExtractionOptions?)"/>, with the lines in the
    /// order of <see cref="PdfTextSearchOptions.ReadingOrder"/> joined by a space, each run of white space replaced by one
    /// space, and the options applied (see <see cref="PdfTextSearchOptions"/>). The glyphs whose position is not a finite
    /// number are not searched. A string whose text is empty once normalized has no match.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    /// <exception cref="PdfException">The content of the page cannot be read (when the matches are enumerated).</exception>
    public IEnumerable<PdfTextMatch> FindText(string text, PdfTextSearchOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        options ??= PdfTextSearchOptions.Default;
        return Find(this, Document.Pages.IndexOf(this), text, options);

        static IEnumerable<PdfTextMatch> Find(PdfPage page, int pageIndex, string text, PdfTextSearchOptions options)
        {
            using var index = TextSearchIndex.Create(page, pageIndex, options);
            foreach (var match in index.Find(text))
            {
                yield return match;
            }
        }
    }

    /// <summary>
    /// Finds the matches of a regular expression in the text of the page. A match can span several words and lines: a line
    /// break is a space.
    /// </summary>
    /// <param name="pattern">The regular expression. <see cref="PdfTextSearchOptions.IgnoreCase"/> and <see cref="PdfTextSearchOptions.WholeWord"/> do not apply to it: use its own options.</param>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="PdfTextSearchOptions.Default"/>.</param>
    /// <returns>The matches that are not empty, in the order of the text. The text of the page is extracted when the enumeration starts.</returns>
    /// <remarks>
    /// The regular expression runs on the text described by <see cref="FindText(string, PdfTextSearchOptions?)"/>: the
    /// white space is one space (<c>\n</c> never matches). <see cref="PdfTextMatch.GetGroup(int)"/> gives the glyphs and
    /// the boxes of a group.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="pattern"/> is <see langword="null"/>.</exception>
    /// <exception cref="PdfException">The content of the page cannot be read (when the matches are enumerated).</exception>
    /// <exception cref="RegexMatchTimeoutException">The regular expression takes longer than its timeout (when the matches are enumerated).</exception>
    public IEnumerable<PdfTextMatch> FindText(Regex pattern, PdfTextSearchOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        options ??= PdfTextSearchOptions.Default;
        return Find(this, Document.Pages.IndexOf(this), pattern, options);

        static IEnumerable<PdfTextMatch> Find(PdfPage page, int pageIndex, Regex pattern, PdfTextSearchOptions options)
        {
            using var index = TextSearchIndex.Create(page, pageIndex, options);
            foreach (var match in index.Find(pattern))
            {
                yield return match;
            }
        }
    }

    /// <summary>
    /// Removes the occurrences of a string from the page: the glyphs of each match (<see cref="FindText(string, PdfTextSearchOptions?)"/>)
    /// are redacted by <see cref="Redact(IEnumerable{PdfRectangle}, PdfRedactionOptions?)"/>, with areas tight to their boxes.
    /// </summary>
    /// <param name="text">The string to remove.</param>
    /// <param name="searchOptions">The options of the search, or <see langword="null"/> for <see cref="PdfTextSearchOptions.Default"/>.</param>
    /// <param name="redactionOptions">The options of the redaction, or <see langword="null"/> for <see cref="PdfRedactionOptions.Default"/>.</param>
    /// <returns>The matches and what was removed.</returns>
    /// <remarks>See <see cref="RedactText(IEnumerable{PdfTextMatch}, PdfRedactionOptions?)"/>.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    /// <exception cref="PdfException">The content of the page cannot be read or redacted (see <see cref="Redact(IEnumerable{PdfRectangle}, PdfRedactionOptions?)"/>).</exception>
    /// <exception cref="InvalidOperationException">No object number is left for the new content.</exception>
    public PdfTextRedactionResult RedactText(string text, PdfTextSearchOptions? searchOptions = null, PdfRedactionOptions? redactionOptions = null) => RedactText(FindText(text, searchOptions).ToList(), redactionOptions);

    /// <summary>
    /// Removes the matches of a regular expression from the page: the glyphs of each match (<see cref="FindText(Regex, PdfTextSearchOptions?)"/>)
    /// are redacted by <see cref="Redact(IEnumerable{PdfRectangle}, PdfRedactionOptions?)"/>, with areas tight to their boxes.
    /// </summary>
    /// <param name="pattern">The regular expression.</param>
    /// <param name="searchOptions">The options of the search, or <see langword="null"/> for <see cref="PdfTextSearchOptions.Default"/>.</param>
    /// <param name="redactionOptions">The options of the redaction, or <see langword="null"/> for <see cref="PdfRedactionOptions.Default"/>.</param>
    /// <returns>The matches and what was removed.</returns>
    /// <remarks>To remove a group only, redact the groups of the matches (<see cref="PdfTextMatch.GetGroup(int)"/>) with <see cref="RedactText(IEnumerable{PdfTextMatch}, PdfRedactionOptions?)"/>.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="pattern"/> is <see langword="null"/>.</exception>
    /// <exception cref="PdfException">The content of the page cannot be read or redacted (see <see cref="Redact(IEnumerable{PdfRectangle}, PdfRedactionOptions?)"/>).</exception>
    /// <exception cref="RegexMatchTimeoutException">The regular expression takes longer than its timeout.</exception>
    /// <exception cref="InvalidOperationException">No object number is left for the new content.</exception>
    public PdfTextRedactionResult RedactText(Regex pattern, PdfTextSearchOptions? searchOptions = null, PdfRedactionOptions? redactionOptions = null) => RedactText(FindText(pattern, searchOptions).ToList(), redactionOptions);

    /// <summary>
    /// Removes matches found on the page: their glyphs are redacted by <see cref="Redact(IEnumerable{PdfRectangle}, PdfRedactionOptions?)"/>,
    /// with areas tight to their boxes.
    /// </summary>
    /// <param name="matches">The matches, found on this page since its last change.</param>
    /// <param name="options">The options of the redaction, or <see langword="null"/> for <see cref="PdfRedactionOptions.Default"/>.</param>
    /// <returns>The matches and what was removed.</returns>
    /// <remarks>
    /// <para>
    /// The areas are the boxes of the parts of the matches on each line (<see cref="PdfTextMatch.Bounds"/>), and the box of
    /// each glyph for text that is neither horizontal nor vertical. They are made smaller where they touch the box of
    /// another glyph of the page, so that the glyphs around a match stay, as long as they still touch every glyph of the
    /// match. A glyph that cannot be avoided this way (a glyph that overlaps a glyph of the match, a glyph next to rotated
    /// text), whose outline reaches into an area (such as the overhang of an italic letter), or whose text cannot be
    /// extracted is removed with the match.
    /// </para>
    /// <para>
    /// The paths, the shadings and the pixels of the images are redacted in the whole boxes of the matches, not only in the
    /// smaller areas: on a scanned page, the visible word is an image. They can lose a part of a neighbor line that overlaps
    /// the boxes. The annotations that touch the areas are removed (see <see cref="Redact(IEnumerable{PdfRectangle}, PdfRedactionOptions?)"/>,
    /// whose remarks apply). The areas are painted with <see cref="PdfRedactionOptions.FillColor"/>: their size, tight to the
    /// matches, shows the width of the text removed.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="matches"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">A match was found on another page.</exception>
    /// <exception cref="PdfException">The content of the page cannot be read or redacted (see <see cref="Redact(IEnumerable{PdfRectangle}, PdfRedactionOptions?)"/>).</exception>
    /// <exception cref="InvalidOperationException">No object number is left for the new content.</exception>
    public PdfTextRedactionResult RedactText(IEnumerable<PdfTextMatch> matches, PdfRedactionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(matches);
        var list = matches.ToList();
        foreach (var match in list)
        {
            if (match is null || !ReferenceEquals(match.Page.Dictionary, Dictionary))
                throw new ArgumentException("The matches must be found on this page", nameof(matches));
        }

        var results = new Dictionary<int, PdfRedactionResult>();
        if (list.Count > 0)
        {
            using var batch = new RedactionBatch(Document, hasSeveralPages: false);
            results.Add(list[0].PageIndex, RedactTextCore(list, options ?? PdfRedactionOptions.Default, batch));
        }

        return new PdfTextRedactionResult(list, results);
    }

    internal PdfRedactionResult RedactTextCore(List<PdfTextMatch> matches, PdfRedactionOptions options, RedactionBatch batch)
    {
        var (areas, boxes) = matches[0].Index.GetRedactionAreas(matches);
        return RedactCore(areas, options, batch, boxes);
    }
}
