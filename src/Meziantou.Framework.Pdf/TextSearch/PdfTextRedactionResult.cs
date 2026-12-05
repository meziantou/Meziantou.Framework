using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf;

/// <summary>What the redaction of text (<see cref="PdfPage.RedactText(string, PdfTextSearchOptions?, PdfRedactionOptions?)"/>, <see cref="PdfDocument.RedactText(string, PdfTextSearchOptions?, PdfRedactionOptions?)"/>) removed.</summary>
public sealed class PdfTextRedactionResult
{
    private readonly Dictionary<int, PdfRedactionResult> _pageResults;

    internal PdfTextRedactionResult(IReadOnlyList<PdfTextMatch> matches, Dictionary<int, PdfRedactionResult> pageResults)
    {
        Matches = matches;
        _pageResults = pageResults;
    }

    /// <summary>Gets the matches that were redacted, in the order of the pages. Their glyphs and boxes are those of the pages before the redaction.</summary>
    public IReadOnlyList<PdfTextMatch> Matches { get; }

    /// <summary>Gets the number of matches that were redacted.</summary>
    public int MatchCount => Matches.Count;

    /// <summary>Gets what the redaction removed from each page that has a match, by the index of the page in <see cref="PdfDocument.Pages"/>.</summary>
    public IReadOnlyDictionary<int, PdfRedactionResult> PageResults => _pageResults;

    /// <summary>Gets the number of glyphs removed from the pages: the glyphs of the matches, and the glyphs that paint in their areas.</summary>
    public int RemovedGlyphCount => _pageResults.Values.Sum(result => result.RemovedGlyphCount);

    /// <summary>Gets a value indicating whether anything was removed from the pages.</summary>
    public bool HasChanges => _pageResults.Values.Any(result => result.HasChanges);

    /// <summary>
    /// Finds the resources that still hold content removed from the pages (see <see cref="PdfRedactionResult.FindRetainedResources"/>):
    /// the forms, the images and the content streams the redaction replaced, when something else of the document uses them.
    /// </summary>
    /// <returns>The references to the resources, empty when a full save writes none of them.</returns>
    /// <exception cref="PdfException">The document cannot be read.</exception>
    public IReadOnlyList<PdfReference> FindRetainedResources()
    {
        var result = new List<PdfReference>();
        var found = new HashSet<PdfReference>();
        foreach (var pageResult in _pageResults.Values)
        {
            foreach (var reference in pageResult.FindRetainedResources())
            {
                if (found.Add(reference))
                {
                    result.Add(reference);
                }
            }
        }

        return result;
    }
}
