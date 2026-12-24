namespace Meziantou.Framework.Pdf;

/// <summary>What a page has for the extraction of its tables, read once for all the regions of the page.</summary>
internal sealed class PdfTableSource
{
    private readonly PdfPage _page;
    private List<(PdfTextWord Word, double X, double Y)>? _words;
    private List<(double X1, double Y1, double X2, double Y2)>? _rules;
    private IReadOnlyList<PdfImageOccurrence>? _images;

    public PdfTableSource(PdfPage page, PdfTableExtractionOptions options)
    {
        _page = page;
        Options = options;
    }

    public PdfTableExtractionOptions Options { get; }

    /// <summary>Gets the words of the page, with the center of their boxes.</summary>
    public List<(PdfTextWord Word, double X, double Y)> Words => _words ??= [.. _page.ExtractTextLayout().Lines
        .SelectMany(line => line.Words)
        .Select(word => (word, (word.Bounds.Left + word.Bounds.Right) / 2, (word.Bounds.Bottom + word.Bounds.Top) / 2))];

    /// <summary>Gets the segments that can be the lines of a grid.</summary>
    public List<(double X1, double Y1, double X2, double Y2)> Rules => _rules ??= PdfPageElements.GetRules(_page, Options.MaxRuleThickness);

    public IReadOnlyList<PdfImageOccurrence> Images => _images ??= _page.GetImages();
}
