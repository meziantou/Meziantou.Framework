using Meziantou.Framework.FileConversionTool.Inputs;
using Meziantou.Framework.Pdf;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.FileConversionTool.Outputs;

/// <summary>
/// Copies what goes with the pages that are imported in a new document: the outlines, the links between the documents, the page
/// labels, the attached files and the properties of the document. What refers to a page that the output does not have is left out.
/// </summary>
internal sealed class PdfNavigationCopier
{
    private readonly PdfDocument _document;
    private readonly FullPath _outputPath;
    private readonly List<(ConversionPage Page, PdfPage Output)> _pages = [];

    // The page of the output of each page of the sources
    private readonly Dictionary<(PdfDocument Document, int PageIndex), PdfPage> _outputPages = [];

    // The first page of each document of the inputs, and its source
    private readonly Dictionary<string, (PdfPage Page, PdfPageSource? Source)> _documentPages = new(StringComparer.Ordinal);

    public PdfNavigationCopier(PdfDocument document, FullPath outputPath)
    {
        _document = document;
        _outputPath = outputPath;
    }

    /// <summary>Adds a page of the output, in order.</summary>
    public void AddPage(ConversionPage page, PdfPage output)
    {
        _pages.Add((page, output));
        var source = page.GetPdfSource();
        if (source is not null)
        {
            _outputPages.TryAdd((source.Document, source.Document.Pages.IndexOf(page.GetPdfPage()!)), output);
        }

        if (page.DocumentKey is { } key)
        {
            _documentPages.TryAdd(key, (output, source));
        }
    }

    /// <summary>Copies the outlines, the links, the page labels and the properties, once all the pages are added.</summary>
    /// <param name="copyAttachments">Whether the attached files of the PDF inputs are copied.</param>
    public void Copy(bool copyAttachments)
    {
        CopyLinks();
        CopyOutlines();
        CopyPageLabels();
        CopyProperties();
        if (copyAttachments)
        {
            CopyAttachments();
        }
    }

    /// <summary>Replaces the links to the URLs that only exist in the tool.</summary>
    private void CopyLinks()
    {
        foreach (var (page, output) in _pages)
        {
            if (page.GetPdfSource()?.Links is not { } links)
                continue;

            foreach (var annotation in output.Annotations.OfType<PdfLinkAnnotation>().ToList())
            {
                if (annotation.Uri?.OriginalString is not { } url || !links.IsInternalUrl(url))
                    continue;

                var fragmentIndex = url.IndexOf('#', StringComparison.Ordinal);
                var fragment = fragmentIndex < 0 ? "" : url[(fragmentIndex + 1)..];
                if (links.GetDocumentKey(url) is { } key && _documentPages.TryGetValue(key, out var target))
                {
                    var anchor = target.Source is null ? null : FindAnchor(target.Source, fragment);
                    annotation.Action = PdfAction.GoTo((anchor is null ? null : MapDestination(target.Source!.Document, anchor)) ?? PdfDestination.Fit(target.Page));
                }
                else if (links.GetFile(url) is { } file && File.Exists(file) && GetRelativeUrl(file) is { } relativeUrl && annotation.Action is { } action)
                {
                    action.Dictionary[PdfName.Create("URI")] = PdfString.FromBytes(Encoding.UTF8.GetBytes(url.IndexOfAny(['?', '#']) is >= 0 and var suffixIndex ? relativeUrl + url[suffixIndex..] : relativeUrl));
                }
                else
                {
                    output.Annotations.Remove(annotation);
                }
            }
        }
    }

    // The URL has the fragment percent-encoded or as it is in the document: https://html.spec.whatwg.org/multipage/browsing-the-web.html#find-a-potential-indicated-element
    private static PdfDestination? FindAnchor(PdfPageSource source, string fragment)
        => fragment.Length > 0 && source.Anchors is { } anchors ? anchors.GetValueOrDefault(fragment) ?? anchors.GetValueOrDefault(Uri.UnescapeDataString(fragment)) : null;

    /// <summary>Gets the URL of a file from the folder of the output, or null when there is none (another drive).</summary>
    private string? GetRelativeUrl(FullPath file)
    {
        var relativePath = file.MakePathRelativeTo(_outputPath.Parent);
        if (Path.IsPathRooted(relativePath))
            return null;

        return string.Join('/', relativePath.Replace('\\', '/').Split('/').Select(Uri.EscapeDataString));
    }

    /// <summary>Gets the destination in the output of a destination of a source, or null when the output does not have its page.</summary>
    private PdfDestination? MapDestination(PdfDocument source, PdfDestination destination)
    {
        if (!_outputPages.TryGetValue((source, source.Pages.IndexOf(destination.Page)), out var page))
            return null;

        return destination.Kind switch
        {
            PdfDestinationKind.Xyz => PdfDestination.Xyz(page, destination.Left, destination.Top, destination.Zoom),
            PdfDestinationKind.FitHorizontally => PdfDestination.FitHorizontally(page, destination.Top),
            PdfDestinationKind.FitVertically => PdfDestination.FitVertically(page, destination.Left),
            _ => PdfDestination.Fit(page),
        };
    }

    private void CopyOutlines()
    {
        var inputs = _pages.GroupBy(item => item.Page.Input).ToList();
        foreach (var input in inputs)
        {
            var items = new List<PdfOutlineItem>();
            foreach (var source in input.Select(item => item.Page.GetPdfSource()).OfType<PdfPageSource>().Distinct())
            {
                items.AddRange(MapItems(source.Document, source.Document.Outlines));
            }

            if (items.Count is 0)
                continue;

            // The items of each input are under an item with its title
            if (inputs.Count > 1 && input.Key is { } document)
            {
                var title = string.IsNullOrWhiteSpace(document.Title) ? FileFormat.GetNameWithoutExtension(document.Path.Name) : document.Title;
                var parent = new PdfOutlineItem(title, PdfDestination.Fit(input.First().Output)) { IsOpen = true };
                foreach (var item in items)
                {
                    parent.Children.Add(item);
                }

                items = [parent];
            }

            foreach (var item in items)
            {
                _document.Outlines.Add(item);
            }
        }
    }

    private IEnumerable<PdfOutlineItem> MapItems(PdfDocument source, PdfOutlineCollection items)
    {
        foreach (var item in items)
        {
            var children = MapItems(source, item.Children).ToList();
            var sourceDestination = item.Destination ?? (item.Action as PdfGoToAction)?.Destination;
            var destination = sourceDestination is null ? null : MapDestination(source, sourceDestination);
            var uri = (item.Action as PdfUriAction)?.Uri;

            // An item without destination is kept for its children
            if (destination is null && uri is null && children.Count is 0)
                continue;

            var result = new PdfOutlineItem(item.Title, destination) { Color = item.Color, IsBold = item.IsBold, IsItalic = item.IsItalic, IsOpen = item.IsOpen };
            if (uri is not null)
            {
                result.Action = PdfAction.OpenUri(uri);
            }

            foreach (var child in children)
            {
                result.Children.Add(child);
            }

            yield return result;
        }
    }

    /// <summary>Keeps the label of each page of the PDF inputs. The other pages are labelled with their number in the output.</summary>
    private void CopyPageLabels()
    {
        if (!_pages.Exists(item => item.Page.GetPdfSource() is { Document.PageLabels.Count: > 0 }))
            return;

        var ranges = new Dictionary<PdfDocument, KeyValuePair<int, PdfPageLabel>[]>();
        PdfPageLabel? previous = null;
        for (var i = 0; i < _pages.Count; i++)
        {
            var label = GetPageLabel(_pages[i].Page, i, ranges);
            if (previous is null || label.Style != previous.Style || label.Prefix != previous.Prefix || label.StartNumber != previous.StartNumber + 1)
            {
                _document.PageLabels.Set(i, label);
            }

            previous = label;
        }
    }

    private static PdfPageLabel GetPageLabel(ConversionPage page, int outputIndex, Dictionary<PdfDocument, KeyValuePair<int, PdfPageLabel>[]> ranges)
    {
        if (page.GetPdfSource()?.Document is { PageLabels.Count: > 0 } source)
        {
            if (!ranges.TryGetValue(source, out var sourceRanges))
            {
                sourceRanges = [.. source.PageLabels];
                ranges.Add(source, sourceRanges);
            }

            var index = source.Pages.IndexOf(page.GetPdfPage()!);
            foreach (var (start, label) in sourceRanges.AsEnumerable().Reverse())
            {
                if (start <= index)
                    return new PdfPageLabel(label.Style, label.Prefix, (int)Math.Min(int.MaxValue - 1L, (long)label.StartNumber + index - start));
            }
        }

        return new PdfPageLabel(PdfPageLabelStyle.Decimal, prefix: null, outputIndex + 1);
    }

    /// <summary>Copies the properties of the only input, and the language when all the documents have the same one.</summary>
    private void CopyProperties()
    {
        var languages = _pages.Select(item => item.Page.GetPdfSource()?.Document.Language).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (languages is [{ Length: > 0 } language])
        {
            _document.Language = language;
        }

        if (_pages.Select(item => item.Page.Input).Distinct().ToList() is not [PdfInputDocument { Document: var source }])
            return;

        var information = _document.Information;
        information.Subject = source.Information.Subject;
        information.Keywords = source.Information.Keywords;
        information.Creator = source.Information.Creator;
        information.CreationDate = source.Information.CreationDate;

        if (source.PageMode != _document.PageMode)
        {
            _document.PageMode = source.PageMode;
        }

        if (source.PageLayout != _document.PageLayout)
        {
            _document.PageLayout = source.PageLayout;
        }

        if (source.ViewerPreferences.Dictionary is null)
            return;

        var from = source.ViewerPreferences;
        var to = _document.ViewerPreferences;
        to.Direction = from.Direction;
        to.DisplayDocumentTitle = from.DisplayDocumentTitle;
        to.CenterWindow = from.CenterWindow;
        to.FitWindow = from.FitWindow;
        to.HideMenubar = from.HideMenubar;
        to.HideToolbar = from.HideToolbar;
        to.HideWindowUI = from.HideWindowUI;
        to.NonFullScreenPageMode = from.NonFullScreenPageMode;
        to.DisablePrintScaling = from.DisablePrintScaling;
        to.Duplex = from.Duplex;
        to.NumberOfCopies = from.NumberOfCopies;
        to.PickTrayByPdfSize = from.PickTrayByPdfSize;
    }

    private void CopyAttachments()
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in _pages.Select(item => item.Page.Input).OfType<PdfInputDocument>().Distinct())
        {
            foreach (var file in source.Document.EmbeddedFiles)
            {
                // The names are unique in a document
                var fileName = string.IsNullOrEmpty(file.FileName) ? "attachment" : file.FileName;
                var name = fileName;
                for (var i = 2; !names.Add(name); i++)
                {
                    name = $"{Path.GetFileNameWithoutExtension(fileName)} ({i.ToString(CultureInfo.InvariantCulture)}){Path.GetExtension(fileName)}";
                }

                _document.EmbeddedFiles.Add(name, file.GetData(), new PdfEmbeddedFileOptions
                {
                    CreationDate = file.CreationDate,
                    ModificationDate = file.ModificationDate,
                    Description = file.Description,
                    MimeType = file.MimeType,
                    Relationship = file.Relationship,
                });
            }
        }
    }
}
