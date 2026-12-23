using Meziantou.Framework.FileConversionTool.Inputs;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.Pdf;
using Meziantou.Framework.Pdf.Rendering;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Imaging;
using Meziantou.Framework.WebPlatform.PdfRendering;

namespace Meziantou.Framework.FileConversionTool.Layout;

/// <summary>
/// Lays out an HTML document on pages, with its style sheets: as PDF pages for a PDF output (vector text), as images
/// otherwise. The documents never run scripts: the browsing context has no script engine.
/// </summary>
internal static class LayoutRenderer
{
    private const double CssPixelsPerPoint = 96.0 / 72.0;

    /// <summary>
    /// Lays out a document on pages. The document is laid out when the enumeration starts, and the image of a page is rendered when
    /// the page is enumerated: the images of the pages are not in memory at the same time.
    /// </summary>
    /// <param name="loader">The loader of the document and of its resources.</param>
    /// <param name="url">The URL of the document.</param>
    /// <param name="pageSize">The size of the pages.</param>
    /// <param name="settings">The settings: the margin, the font size and the resolution of the images.</param>
    /// <param name="renderToPdf">Whether the pages are PDF pages, rather than images.</param>
    /// <param name="firstPageNumber">The number of the page before the first page of the document.</param>
    /// <param name="links">The links between the documents, to replace in a PDF output.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <exception cref="ConversionException">The margins do not fit in the page.</exception>
    public static IEnumerable<ConversionPage> Render(DocumentLoader loader, string url, PdfSize pageSize, ConversionSettings settings, bool renderToPdf, int firstPageNumber, DocumentLinks links, CancellationToken cancellationToken)
    {
        var margin = PageSize.MillimetersToPoints(settings.LayoutMargin) * CssPixelsPerPoint;
        if (2 * margin >= Math.Min(pageSize.Width, pageSize.Height) * CssPixelsPerPoint)
            throw new ConversionException("The --layout-margin is larger than the page: set a smaller margin, or a larger --layout-page-size") { IsFatal = true };

        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            DocumentLoader = loader,
            RenderingBackend = new ImagingRenderingBackend(),

            // A document that refreshes itself, or goes to another page, is the document to convert
            DeclarativeRefreshEnabled = false,
        });

        context.Navigate(url);
        RunUntilIdle(context, cancellationToken);

        AddUserStyleSheet(context.Document, settings);
        RunUntilIdle(context, cancellationToken);

        var printOptions = new PrintOptions
        {
            PageWidth = pageSize.Width * CssPixelsPerPoint,
            PageHeight = pageSize.Height * CssPixelsPerPoint,
            MarginTop = margin,
            MarginRight = margin,
            MarginBottom = margin,
            MarginLeft = margin,
            PreferCssPageSize = false,
        };

        var pageNumber = firstPageNumber;
        if (renderToPdf)
        {
            var (document, source) = PrintToPdf(context, links, printOptions);
            foreach (var page in document.Pages)
            {
                pageNumber++;
                yield return new PrintedPdfPage(pageNumber, page, source, settings) { DocumentKey = links.GetDocumentKey(url) };
            }
        }
        else
        {
            foreach (var image in context.EnumeratePages(printOptions, new ScreenshotOptions { DevicePixelRatio = settings.Dpi / 96 }))
            {
                pageNumber++;
                yield return new RenderedImagePage(pageNumber, image);
            }
        }
    }

    /// <summary>Prints the document of a browsing context, with what is needed to merge its outline and its links in another document.</summary>
    public static (PdfDocument Document, PdfPageSource Source) PrintToPdf(BrowsingContext context, DocumentLinks links, PrintOptions printOptions)
    {
        var anchors = new Dictionary<string, PdfDestination>(StringComparer.Ordinal);
        var document = context.PrintToPdf(printOptions, new PdfPrintOptions { AnchorCallback = (name, destination) => anchors.TryAdd(name, destination) });
        return (document, new PdfPageSource(document) { Anchors = anchors, Links = links });
    }

    /// <summary>Runs the tasks of a document, such as the ones that load it, until there is none, or until the cancellation.</summary>
    public static void RunUntilIdle(BrowsingContext context, CancellationToken cancellationToken)
    {
        var eventLoop = context.EventLoop;
        eventLoop.PerformMicrotaskCheckpoint();
        eventLoop.PromoteDueTimers();
        cancellationToken.ThrowIfCancellationRequested();
        while (eventLoop.RunTask())
        {
            cancellationToken.ThrowIfCancellationRequested();
            eventLoop.PromoteDueTimers();
        }
    }

    private static void AddUserStyleSheet(Document document, ConversionSettings settings)
    {
        if (settings.LayoutFontSize is not { } fontSize)
            return;

        var parent = (Node?)document.Head ?? document.DocumentElement;
        if (parent is null)
            return;

        var style = document.CreateElement("style");

        // The style sheets of many documents set the size of the body in px or pt: the size of the root element would have no effect
        style.TextContent = string.Create(CultureInfo.InvariantCulture, $"html, body {{ font-size: {fontSize}pt !important; }}");
        parent.AppendChild(style);
    }

    internal sealed class PrintedPdfPage(int pageNumber, PdfPage page, PdfPageSource source, ConversionSettings settings) : ConversionPage(pageNumber)
    {
        public override PdfPage? GetPdfPage() => page;

        public override PdfPageSource? GetPdfSource() => source;

        public override Image RenderImage(CancellationToken cancellationToken) => PdfRenderer.RenderPage(page, new PdfRenderOptions { Dpi = settings.Dpi }, cancellationToken);
    }

    internal sealed class RenderedImagePage(int pageNumber, Image image) : ConversionPage(pageNumber)
    {
        private Image? _image = image;

        // The image is given once: the caller owns it
        public override Image RenderImage(CancellationToken cancellationToken)
        {
            var result = _image ?? throw new InvalidOperationException("The image of the page is already used");
            _image = null;
            return result;
        }

        public override void Discard()
        {
            _image?.Dispose();
            _image = null;
        }
    }
}
