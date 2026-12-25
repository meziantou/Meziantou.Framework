using System.Text.RegularExpressions;
using Meziantou.Framework.Pdf.Structure;

namespace Meziantou.Framework.Pdf;

public sealed partial class PdfDocument
{
    /// <summary>
    /// Replaces the occurrences of a string on every page by another text (see
    /// <see cref="PdfPage.ReplaceText(IEnumerable{PdfTextMatch}, string, PdfTextReplaceOptions?)"/>). The pages are searched
    /// and changed one after the other.
    /// </summary>
    /// <param name="text">The string to replace.</param>
    /// <param name="replacement">The text shown in its place.</param>
    /// <param name="searchOptions">The options of the search, or <see langword="null"/> for <see cref="PdfTextSearchOptions.Default"/>.</param>
    /// <param name="options">The options of the replacement, or <see langword="null"/> for <see cref="PdfTextReplaceOptions.Default"/>.</param>
    /// <returns>The matches replaced and those left as they are.</returns>
    /// <remarks>When a page throws, the pages before it are changed and the others are not.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> or <paramref name="replacement"/> is <see langword="null"/>.</exception>
    /// <exception cref="PdfException">The content of a page cannot be read.</exception>
    public PdfTextReplaceResult ReplaceText(string text, string replacement, PdfTextSearchOptions? searchOptions = null, PdfTextReplaceOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(replacement);
        return ReplaceText(page => page.FindText(text, searchOptions), replacement, options);
    }

    /// <summary>
    /// Replaces the matches of a regular expression on every page by another text (see
    /// <see cref="PdfPage.ReplaceText(Regex, string, PdfTextSearchOptions?, PdfTextReplaceOptions?)"/>).
    /// </summary>
    /// <param name="pattern">The regular expression.</param>
    /// <param name="replacement">The replacement pattern: <c>$1</c> and <c>${name}</c> are the groups of the match.</param>
    /// <param name="searchOptions">The options of the search, or <see langword="null"/> for <see cref="PdfTextSearchOptions.Default"/>.</param>
    /// <param name="options">The options of the replacement, or <see langword="null"/> for <see cref="PdfTextReplaceOptions.Default"/>.</param>
    /// <returns>The matches replaced and those left as they are.</returns>
    /// <remarks>When a page throws, the pages before it are changed and the others are not.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="pattern"/> or <paramref name="replacement"/> is <see langword="null"/>.</exception>
    /// <exception cref="PdfException">The content of a page cannot be read.</exception>
    /// <exception cref="RegexMatchTimeoutException">The regular expression takes longer than its timeout.</exception>
    public PdfTextReplaceResult ReplaceText(Regex pattern, string replacement, PdfTextSearchOptions? searchOptions = null, PdfTextReplaceOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        ArgumentNullException.ThrowIfNull(replacement);
        return ReplaceText(page => page.FindText(pattern, searchOptions), replacement, options);
    }

    /// <summary>Deletes the occurrences of a string from every page (see <see cref="PdfPage.DeleteText(string, PdfTextSearchOptions?, PdfTextReplaceOptions?)"/>).</summary>
    /// <param name="text">The string to delete.</param>
    /// <param name="searchOptions">The options of the search, or <see langword="null"/> for <see cref="PdfTextSearchOptions.Default"/>.</param>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="PdfTextReplaceOptions.Default"/>.</param>
    /// <returns>The matches deleted and those left as they are.</returns>
    /// <remarks>When a page throws, the pages before it are changed and the others are not.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    /// <exception cref="PdfException">The content of a page cannot be read.</exception>
    public PdfTextReplaceResult DeleteText(string text, PdfTextSearchOptions? searchOptions = null, PdfTextReplaceOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        return ReplaceText(page => page.FindText(text, searchOptions), "", options);
    }

    /// <summary>Deletes the matches of a regular expression from every page (see <see cref="PdfPage.DeleteText(Regex, PdfTextSearchOptions?, PdfTextReplaceOptions?)"/>).</summary>
    /// <param name="pattern">The regular expression.</param>
    /// <param name="searchOptions">The options of the search, or <see langword="null"/> for <see cref="PdfTextSearchOptions.Default"/>.</param>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="PdfTextReplaceOptions.Default"/>.</param>
    /// <returns>The matches deleted and those left as they are.</returns>
    /// <remarks>When a page throws, the pages before it are changed and the others are not.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="pattern"/> is <see langword="null"/>.</exception>
    /// <exception cref="PdfException">The content of a page cannot be read.</exception>
    /// <exception cref="RegexMatchTimeoutException">The regular expression takes longer than its timeout.</exception>
    public PdfTextReplaceResult DeleteText(Regex pattern, PdfTextSearchOptions? searchOptions = null, PdfTextReplaceOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        return ReplaceText(page => page.FindText(pattern, searchOptions), "", options);
    }

    private PdfTextReplaceResult ReplaceText(Func<PdfPage, IEnumerable<PdfTextMatch>> find, string replacement, PdfTextReplaceOptions? options)
    {
        var structureContent = new StructureContentBatch(this);
        var replaced = new List<PdfTextMatch>();
        var skipped = new List<PdfSkippedTextMatch>();
        try
        {
            foreach (var page in Pages)
            {
                var result = page.ReplaceText(find(page).ToList(), replacement, options, structureContent);
                replaced.AddRange(result.ReplacedMatches);
                skipped.AddRange(result.SkippedMatches);
            }
        }
        finally
        {
            // The pages before one that throws are changed
            structureContent.Complete();
        }

        return new PdfTextReplaceResult(replaced, skipped);
    }
}
