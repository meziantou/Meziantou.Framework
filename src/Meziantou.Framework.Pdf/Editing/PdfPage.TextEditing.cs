using System.Text.RegularExpressions;
using Meziantou.Framework.Pdf.Editing;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Redaction;
using Meziantou.Framework.Pdf.Structure;

namespace Meziantou.Framework.Pdf;

public sealed partial class PdfPage
{
    /// <summary>
    /// Replaces the occurrences of a string on the page by another text, in the content stream that shows them (see
    /// <see cref="ReplaceText(IEnumerable{PdfTextMatch}, string, PdfTextReplaceOptions?)"/>).
    /// </summary>
    /// <param name="text">The string to replace.</param>
    /// <param name="replacement">The text shown in its place.</param>
    /// <param name="searchOptions">The options of the search, or <see langword="null"/> for <see cref="PdfTextSearchOptions.Default"/>.</param>
    /// <param name="options">The options of the replacement, or <see langword="null"/> for <see cref="PdfTextReplaceOptions.Default"/>.</param>
    /// <returns>The matches replaced and those left as they are.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> or <paramref name="replacement"/> is <see langword="null"/>.</exception>
    /// <exception cref="PdfException">The content of the page cannot be read.</exception>
    public PdfTextReplaceResult ReplaceText(string text, string replacement, PdfTextSearchOptions? searchOptions = null, PdfTextReplaceOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(replacement);
        return ReplaceText(FindText(text, searchOptions).ToList(), replacement, options);
    }

    /// <summary>
    /// Replaces the matches of a regular expression on the page by another text (see
    /// <see cref="ReplaceText(IEnumerable{PdfTextMatch}, string, PdfTextReplaceOptions?)"/>). The replacement can refer to
    /// the groups of the match, as <see cref="Regex.Replace(string, string)"/> does (<c>$1</c>, <c>${name}</c>).
    /// </summary>
    /// <param name="pattern">The regular expression.</param>
    /// <param name="replacement">The replacement pattern.</param>
    /// <param name="searchOptions">The options of the search, or <see langword="null"/> for <see cref="PdfTextSearchOptions.Default"/>.</param>
    /// <param name="options">The options of the replacement, or <see langword="null"/> for <see cref="PdfTextReplaceOptions.Default"/>.</param>
    /// <returns>The matches replaced and those left as they are.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="pattern"/> or <paramref name="replacement"/> is <see langword="null"/>.</exception>
    /// <exception cref="PdfException">The content of the page cannot be read.</exception>
    /// <exception cref="RegexMatchTimeoutException">The regular expression takes longer than its timeout.</exception>
    public PdfTextReplaceResult ReplaceText(Regex pattern, string replacement, PdfTextSearchOptions? searchOptions = null, PdfTextReplaceOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        ArgumentNullException.ThrowIfNull(replacement);
        return ReplaceText(FindText(pattern, searchOptions).ToList(), replacement, options);
    }

    /// <summary>
    /// Replaces matches found on this page by another text: the text operator that shows the first glyph of a match shows the
    /// replacement in its place, in the same font, size and text state, and the other glyphs of the match are removed. The
    /// glyphs of the page that are not part of a match stay in place (see <see cref="PdfTextReplaceOptions.Fit"/>).
    /// </summary>
    /// <param name="matches">The matches, found on this page since its last change (<see cref="FindText(string, PdfTextSearchOptions?)"/>).</param>
    /// <param name="replacement">
    /// The text shown in place of each match. For the matches of a regular expression, a replacement pattern
    /// (<see cref="Match.Result(string)"/>); an empty text deletes the matches.
    /// </param>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="PdfTextReplaceOptions.Default"/>.</param>
    /// <returns>The matches replaced and those left as they are.</returns>
    /// <remarks>
    /// <para>
    /// The replacement is shown with the font of the replaced text when the font has a glyph for each of its characters: a
    /// code of the font whose text (its <c>/ToUnicode</c> CMap or the glyph names of its encoding) is the character, and
    /// whose glyph the font has (a simple font: a code with a width; a composite font: a code of its <c>/ToUnicode</c>
    /// CMap). A subset font often lacks the glyphs of the replacement: <see cref="PdfTextReplaceOptions.FallbackFont"/> then
    /// shows it, else the match is left as it is.
    /// </para>
    /// <para>
    /// A match in a form XObject is replaced in a copy of the form on this page, so that the other pages that paint the form
    /// keep it; the elements of the structure tree refer to the copy once no page paints the original. The matches written
    /// vertically, the replacement texts (<c>/ActualText</c>) and the text of Type 3 glyphs and annotations are left as they
    /// are, with the reason in <see cref="PdfTextReplaceResult.SkippedMatches"/>.
    /// </para>
    /// <para>The document can still be saved incrementally: the original content stays in the earlier revision of the file.</para>
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="matches"/> or <paramref name="replacement"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">A match was found on another page.</exception>
    /// <exception cref="PdfException">The content of the page cannot be read.</exception>
    public PdfTextReplaceResult ReplaceText(IEnumerable<PdfTextMatch> matches, string replacement, PdfTextReplaceOptions? options = null)
    {
        var structureContent = new StructureContentBatch(Document);
        var result = ReplaceText(matches, replacement, options, structureContent);
        structureContent.Complete();
        return result;
    }

    /// <summary>Replaces matches, and adds the forms it replaces by edited copies to <paramref name="structureContent"/>, which the caller completes.</summary>
    internal PdfTextReplaceResult ReplaceText(IEnumerable<PdfTextMatch> matches, string replacement, PdfTextReplaceOptions? options, StructureContentBatch structureContent)
    {
        ArgumentNullException.ThrowIfNull(matches);
        ArgumentNullException.ThrowIfNull(replacement);
        var list = matches.ToList();
        foreach (var match in list)
        {
            if (match is null || !ReferenceEquals(match.Page.Dictionary, Dictionary))
                throw new ArgumentException("The matches must be found on this page", nameof(matches));
        }

        if (list.Count == 0)
            return new PdfTextReplaceResult([], []);

        using var replacer = new TextReplacer(Document, list.Select(match => (match, match.RegexMatch is { } regexMatch ? regexMatch.Result(replacement) : replacement)), options ?? PdfTextReplaceOptions.Default, structureContent);
        var (replaced, skipped) = replacer.Apply(this);
        return new PdfTextReplaceResult(replaced, skipped);
    }

    /// <summary>Deletes the occurrences of a string from the page: the glyphs that follow stay in place (see <see cref="ReplaceText(IEnumerable{PdfTextMatch}, string, PdfTextReplaceOptions?)"/>).</summary>
    /// <param name="text">The string to delete.</param>
    /// <param name="searchOptions">The options of the search, or <see langword="null"/> for <see cref="PdfTextSearchOptions.Default"/>.</param>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="PdfTextReplaceOptions.Default"/>; <see cref="PdfTextReplacementFit.MoveFollowingText"/> closes the gap in the text operator.</param>
    /// <returns>The matches deleted and those left as they are.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    /// <exception cref="PdfException">The content of the page cannot be read.</exception>
    public PdfTextReplaceResult DeleteText(string text, PdfTextSearchOptions? searchOptions = null, PdfTextReplaceOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        return ReplaceText(FindText(text, searchOptions).ToList(), "", options);
    }

    /// <summary>Deletes the matches of a regular expression from the page (see <see cref="ReplaceText(IEnumerable{PdfTextMatch}, string, PdfTextReplaceOptions?)"/>).</summary>
    /// <param name="pattern">The regular expression.</param>
    /// <param name="searchOptions">The options of the search, or <see langword="null"/> for <see cref="PdfTextSearchOptions.Default"/>.</param>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="PdfTextReplaceOptions.Default"/>.</param>
    /// <returns>The matches deleted and those left as they are.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="pattern"/> is <see langword="null"/>.</exception>
    /// <exception cref="PdfException">The content of the page cannot be read.</exception>
    /// <exception cref="RegexMatchTimeoutException">The regular expression takes longer than its timeout.</exception>
    public PdfTextReplaceResult DeleteText(Regex pattern, PdfTextSearchOptions? searchOptions = null, PdfTextReplaceOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        return ReplaceText(FindText(pattern, searchOptions).ToList(), "", options);
    }

    /// <summary>Deletes matches found on this page (see <see cref="ReplaceText(IEnumerable{PdfTextMatch}, string, PdfTextReplaceOptions?)"/>).</summary>
    /// <param name="matches">The matches, found on this page since its last change.</param>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="PdfTextReplaceOptions.Default"/>.</param>
    /// <returns>The matches deleted and those left as they are.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="matches"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">A match was found on another page.</exception>
    /// <exception cref="PdfException">The content of the page cannot be read.</exception>
    public PdfTextReplaceResult DeleteText(IEnumerable<PdfTextMatch> matches, PdfTextReplaceOptions? options = null) => ReplaceText(matches, "", options);

    /// <summary>Replaces the content of the page by an edited content, and adds the resources it uses.</summary>
    internal void ReplaceContent(RedactedContent content)
    {
        var stream = new PdfStream();
        stream.SetData(content.Data);
        var reference = Document.Objects.Add(stream);
        content.ApplyTo(GetOrCreateResources());
        Dictionary[PdfNames.Contents] = reference;
        _saveStream = null;
    }
}
