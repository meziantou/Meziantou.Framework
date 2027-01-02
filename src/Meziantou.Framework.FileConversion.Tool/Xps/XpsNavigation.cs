using Meziantou.Framework.Pdf;

namespace Meziantou.Framework.FileConversionTool.Xps;

/// <summary>The places of the pages that the links and the outline can go to, and the links, which are added once all the pages are drawn.</summary>
internal sealed class XpsNavigation
{
    private readonly Dictionary<(string Document, string Name), PdfDestination> _anchors = [];
    private readonly Dictionary<string, PdfPage> _pages = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PdfPage> _documents = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(PdfPage Page, string DocumentPartName, string PagePartName, XpsRect Bounds, string Uri)> _links = [];

    public void AddPage(string documentPartName, string pagePartName, PdfPage page)
    {
        _documents.TryAdd(documentPartName, page);
        _pages.TryAdd(pagePartName, page);
    }

    public void AddAnchor(string documentPartName, string name, PdfDestination destination) => _anchors.TryAdd((documentPartName.ToUpperInvariant(), name), destination);

    public void AddLink(PdfPage page, string documentPartName, string pagePartName, XpsRect bounds, string uri) => _links.Add((page, documentPartName, pagePartName, bounds, uri));

    public void WriteLinks(PdfDocument document)
    {
        foreach (var link in _links)
        {
            var rectangle = link.Bounds.ToPdfRectangle();
            if (FindDestination(document, link.DocumentPartName, link.PagePartName, link.Uri) is { } destination)
            {
                link.Page.Annotations.AddLink(rectangle, destination);
            }
            else if (Uri.TryCreate(link.Uri.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto" or "ftp")
            {
                link.Page.Annotations.AddLink(rectangle, uri);
            }
        }
    }

    /// <summary>
    /// Finds the place a URI of the document goes to: a name (<c>#name</c>, <c>../FixedDocument.fdoc#name</c>), the number of a page
    /// (<c>#3</c>), a page (<c>3.fpage</c>) or a document. Returns null when the URI is not one of the document, or the document does not have it.
    /// </summary>
    /// <param name="document">The PDF document.</param>
    /// <param name="documentPartName">The fixed document the URI is in, which a fragment alone refers to.</param>
    /// <param name="basePartName">The part the URI is in.</param>
    /// <param name="uri">The URI.</param>
    public PdfDestination? FindDestination(PdfDocument document, string documentPartName, string basePartName, string uri)
    {
        uri = uri.Trim();
        var separator = uri.IndexOf('#', StringComparison.Ordinal);
        var fragment = separator < 0 ? "" : Uri.UnescapeDataString(uri[(separator + 1)..]);
        var partName = documentPartName;
        if (separator is not 0)
        {
            partName = XpsPackage.ResolvePartName(basePartName, uri);
            if (partName is null)
                return null;
        }

        if (fragment.Length > 0)
        {
            // The names are unique in a fixed document, and a URI can be relative to a page of it
            if (_anchors.TryGetValue((partName.ToUpperInvariant(), fragment), out var anchor) || _anchors.TryGetValue((documentPartName.ToUpperInvariant(), fragment), out anchor))
                return anchor;

            if (int.TryParse(fragment, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number >= 1 && number <= document.Pages.Count)
                return PdfDestination.Fit(document.Pages[number - 1]);
        }

        return _pages.TryGetValue(partName, out var page) || _documents.TryGetValue(partName, out page) ? PdfDestination.Fit(page) : null;
    }
}
