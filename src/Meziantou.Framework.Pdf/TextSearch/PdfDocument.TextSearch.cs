using System.Text.RegularExpressions;
using Meziantou.Framework.Pdf.Redaction;

namespace Meziantou.Framework.Pdf;

public sealed partial class PdfDocument
{
    /// <summary>
    /// Finds the occurrences of a string in the text of the pages (see <see cref="PdfPage.FindText(string, PdfTextSearchOptions?)"/>).
    /// A match does not span two pages.
    /// </summary>
    /// <param name="text">The string to find.</param>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="PdfTextSearchOptions.Default"/>.</param>
    /// <returns>The matches, page after page. The pages are read as the matches are enumerated: stop the enumeration to stop reading them.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    /// <exception cref="PdfException">The content of a page cannot be read (when the matches are enumerated).</exception>
    public IEnumerable<PdfTextMatch> FindText(string text, PdfTextSearchOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        options ??= PdfTextSearchOptions.Default;
        return Find(this, text, options);

        static IEnumerable<PdfTextMatch> Find(PdfDocument document, string text, PdfTextSearchOptions options)
        {
            for (var i = 0; i < document.Pages.Count; i++)
            {
                using var index = TextSearchIndex.Create(document.Pages[i], i, options);
                foreach (var match in index.Find(text))
                {
                    yield return match;
                }
            }
        }
    }

    /// <summary>
    /// Finds the matches of a regular expression in the text of the pages (see <see cref="PdfPage.FindText(Regex, PdfTextSearchOptions?)"/>).
    /// A match does not span two pages.
    /// </summary>
    /// <param name="pattern">The regular expression.</param>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="PdfTextSearchOptions.Default"/>.</param>
    /// <returns>The matches, page after page. The pages are read as the matches are enumerated: stop the enumeration to stop reading them.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="pattern"/> is <see langword="null"/>.</exception>
    /// <exception cref="PdfException">The content of a page cannot be read (when the matches are enumerated).</exception>
    /// <exception cref="RegexMatchTimeoutException">The regular expression takes longer than its timeout (when the matches are enumerated).</exception>
    public IEnumerable<PdfTextMatch> FindText(Regex pattern, PdfTextSearchOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        options ??= PdfTextSearchOptions.Default;
        return Find(this, pattern, options);

        static IEnumerable<PdfTextMatch> Find(PdfDocument document, Regex pattern, PdfTextSearchOptions options)
        {
            for (var i = 0; i < document.Pages.Count; i++)
            {
                using var index = TextSearchIndex.Create(document.Pages[i], i, options);
                foreach (var match in index.Find(pattern))
                {
                    yield return match;
                }
            }
        }
    }

    /// <summary>
    /// Removes the occurrences of a string from every page (see <see cref="PdfPage.RedactText(IEnumerable{PdfTextMatch}, PdfRedactionOptions?)"/>).
    /// The pages are searched and redacted one after the other.
    /// </summary>
    /// <param name="text">The string to remove.</param>
    /// <param name="searchOptions">The options of the search, or <see langword="null"/> for <see cref="PdfTextSearchOptions.Default"/>.</param>
    /// <param name="redactionOptions">The options of the redaction, or <see langword="null"/> for <see cref="PdfRedactionOptions.Default"/>.</param>
    /// <returns>The matches and what was removed from each page.</returns>
    /// <remarks>When a page throws, the pages before it are redacted and the others are not changed.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    /// <exception cref="PdfException">The content of a page cannot be read or redacted (see <see cref="PdfPage.Redact(IEnumerable{PdfRectangle}, PdfRedactionOptions?)"/>).</exception>
    /// <exception cref="InvalidOperationException">No object number is left for the new content.</exception>
    public PdfTextRedactionResult RedactText(string text, PdfTextSearchOptions? searchOptions = null, PdfRedactionOptions? redactionOptions = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        var options = searchOptions ?? PdfTextSearchOptions.Default;
        return RedactText(index => index.Find(text), options, redactionOptions);
    }

    /// <summary>
    /// Removes the matches of a regular expression from every page (see <see cref="PdfPage.RedactText(IEnumerable{PdfTextMatch}, PdfRedactionOptions?)"/>).
    /// The pages are searched and redacted one after the other.
    /// </summary>
    /// <param name="pattern">The regular expression.</param>
    /// <param name="searchOptions">The options of the search, or <see langword="null"/> for <see cref="PdfTextSearchOptions.Default"/>.</param>
    /// <param name="redactionOptions">The options of the redaction, or <see langword="null"/> for <see cref="PdfRedactionOptions.Default"/>.</param>
    /// <returns>The matches and what was removed from each page.</returns>
    /// <remarks>When a page throws, the pages before it are redacted and the others are not changed.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="pattern"/> is <see langword="null"/>.</exception>
    /// <exception cref="PdfException">The content of a page cannot be read or redacted (see <see cref="PdfPage.Redact(IEnumerable{PdfRectangle}, PdfRedactionOptions?)"/>).</exception>
    /// <exception cref="RegexMatchTimeoutException">The regular expression takes longer than its timeout.</exception>
    /// <exception cref="InvalidOperationException">No object number is left for the new content.</exception>
    public PdfTextRedactionResult RedactText(Regex pattern, PdfTextSearchOptions? searchOptions = null, PdfRedactionOptions? redactionOptions = null)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        var options = searchOptions ?? PdfTextSearchOptions.Default;
        return RedactText(index => index.Find(pattern), options, redactionOptions);
    }

    /// <summary>
    /// Removes matches found in the document: the matches of each page are redacted as
    /// <see cref="PdfPage.RedactText(IEnumerable{PdfTextMatch}, PdfRedactionOptions?)"/> redacts them.
    /// </summary>
    /// <param name="matches">The matches, found on the pages of this document since their last change, such as groups of the matches of a regular expression.</param>
    /// <param name="options">The options of the redaction, or <see langword="null"/> for <see cref="PdfRedactionOptions.Default"/>.</param>
    /// <returns>The matches and what was removed from each page.</returns>
    /// <remarks>When a page throws, the pages redacted before it stay redacted.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="matches"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">A match was found in another document.</exception>
    /// <exception cref="PdfException">The content of a page cannot be read or redacted (see <see cref="PdfPage.Redact(IEnumerable{PdfRectangle}, PdfRedactionOptions?)"/>).</exception>
    /// <exception cref="InvalidOperationException">No object number is left for the new content.</exception>
    public PdfTextRedactionResult RedactText(IEnumerable<PdfTextMatch> matches, PdfRedactionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(matches);
        var list = matches.ToList();
        var pages = new Dictionary<PdfPage, List<PdfTextMatch>>(ReferenceEqualityComparer.Instance);
        var order = new List<PdfPage>();
        foreach (var match in list)
        {
            if (match is null || !ReferenceEquals(match.Page.Document, this))
                throw new ArgumentException("The matches must be found in this document", nameof(matches));

            if (!pages.TryGetValue(match.Page, out var pageMatches))
            {
                pageMatches = [];
                pages.Add(match.Page, pageMatches);
                order.Add(match.Page);
            }

            pageMatches.Add(match);
        }

        var results = new Dictionary<int, PdfRedactionResult>();
        using var batch = new RedactionBatch(this, hasSeveralPages: true);
        foreach (var page in order)
        {
            var pageMatches = pages[page];
            results[pageMatches[0].PageIndex] = page.RedactTextCore(pageMatches, options ?? PdfRedactionOptions.Default, batch);
        }

        return new PdfTextRedactionResult(list, results);
    }

    private PdfTextRedactionResult RedactText(Func<TextSearchIndex, IEnumerable<PdfTextMatch>> find, PdfTextSearchOptions searchOptions, PdfRedactionOptions? redactionOptions)
    {
        var options = redactionOptions ?? PdfRedactionOptions.Default;
        var matches = new List<PdfTextMatch>();
        var results = new Dictionary<int, PdfRedactionResult>();
        using var batch = new RedactionBatch(this, hasSeveralPages: true);
        for (var i = 0; i < Pages.Count; i++)
        {
            var page = Pages[i];
            List<PdfTextMatch> pageMatches;
            using (var index = TextSearchIndex.Create(page, i, searchOptions))
            {
                pageMatches = [.. find(index)];
            }

            if (pageMatches.Count == 0)
                continue;

            results.Add(i, page.RedactTextCore(pageMatches, options, batch));
            matches.AddRange(pageMatches);
        }

        return new PdfTextRedactionResult(matches, results);
    }
}
