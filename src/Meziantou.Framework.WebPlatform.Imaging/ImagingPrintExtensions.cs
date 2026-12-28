using Meziantou.Framework.Imaging;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Rendering;

namespace Meziantou.Framework.WebPlatform.Imaging;

/// <summary>
/// Prints the documents of a browsing context into pages (https://drafts.csswg.org/css-page-3/): the document is laid out with
/// the <c>print</c> media type and paginated (the page size, margins and page names of the <c>@page</c> rules, the page
/// breaks), and each page is rendered into its own image.
/// </summary>
/// <remarks>
/// <para>
/// As in the browsers, the <c>beforeprint</c> event is fired at the window (and at the windows of the descendant navigables)
/// before the document is printed, and the <c>afterprint</c> event after it: the listeners can change the document to prepare
/// it for printing. The printing itself does not change the document: its styles and its layout are computed by other engines
/// while it prints, so the screen is neither styled nor laid out again afterwards (no transition starts). As for the
/// screenshots, call it from the thread of the <see cref="DomEventLoop"/> of the browsing context, after the resources are
/// loaded. The images and the fonts that only the print styles use (e.g. in <c>@media print</c>) are fetched by the printing,
/// but they are not drawn by it when they were not loaded before: print the document again once they are.
/// </para>
/// </remarks>
public static class ImagingPrintExtensions
{
    /// <summary>Prints the active document of a browsing context and renders each page.</summary>
    /// <param name="browsingContext">The browsing context.</param>
    /// <param name="printOptions">The page size and the default margins, or null for <see cref="PrintOptions.Default"/>.</param>
    /// <param name="options">The options of the images (the device pixel ratio, the omission of the white paper), or null for the default options.</param>
    /// <returns>One image per page, of the size of its page box in device pixels. The caller owns them.</returns>
    /// <exception cref="InvalidOperationException">The document is not rendered.</exception>
    /// <exception cref="ImageResourceLimitException">A page has more than 268,435,456 pixels, or the drawing of a row of pixels needs more than 512 MiB of memory.</exception>
    public static IReadOnlyList<Image<Rgba32>> RenderPages(this BrowsingContext browsingContext, PrintOptions? printOptions = null, ScreenshotOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(browsingContext);
        return RenderPages(browsingContext.Document, printOptions, options);
    }

    /// <summary>Prints a document and renders each page.</summary>
    /// <param name="document">The document, which must be the active document of a browsing context.</param>
    /// <param name="printOptions">The page size and the default margins, or null for <see cref="PrintOptions.Default"/>.</param>
    /// <param name="options">The options of the images (the device pixel ratio, the omission of the white paper), or null for the default options.</param>
    /// <returns>One image per page, of the size of its page box in device pixels. The caller owns them.</returns>
    /// <exception cref="InvalidOperationException">The document is not rendered (it has no browsing context), it is already being printed, or it has more pages than <see cref="PrintOptions.MaxPages"/>.</exception>
    /// <exception cref="ImageResourceLimitException">A page has more than 268,435,456 pixels, or the drawing of a row of pixels needs more than 512 MiB of memory.</exception>
    public static IReadOnlyList<Image<Rgba32>> RenderPages(this Document document, PrintOptions? printOptions = null, ScreenshotOptions? options = null)
    {
        var pages = RenderPagePixels(document, printOptions, options);
        var result = new Image<Rgba32>[pages.Count];
        for (var i = 0; i < pages.Count; i++)
        {
            var (pixels, width, height) = pages[i];
            result[i] = ImagingScreenshotExtensions.ToImage(pixels, width, height);
        }

        return result;
    }

    /// <summary>
    /// Prints the active document of a browsing context and renders its pages one at a time, as they are enumerated: only the
    /// image of the current page is in memory, and the pages after the last one that is enumerated are not rendered.
    /// </summary>
    /// <inheritdoc cref="EnumeratePages(Document, PrintOptions?, ScreenshotOptions?)" path="/remarks"/>
    /// <param name="browsingContext">The browsing context.</param>
    /// <param name="printOptions">The page size and the default margins, or null for <see cref="PrintOptions.Default"/>.</param>
    /// <param name="options">The options of the images (the device pixel ratio, the omission of the white paper), or null for the default options.</param>
    /// <returns>One image per page, of the size of its page box in device pixels. The caller owns them.</returns>
    /// <exception cref="InvalidOperationException">The document is not rendered.</exception>
    public static IEnumerable<Image<Rgba32>> EnumeratePages(this BrowsingContext browsingContext, PrintOptions? printOptions = null, ScreenshotOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(browsingContext);
        return EnumeratePages(browsingContext.Document, printOptions, options);
    }

    /// <summary>
    /// Prints a document and renders its pages one at a time, as they are enumerated: only the image of the current page is in
    /// memory, and the pages after the last one that is enumerated are not rendered.
    /// </summary>
    /// <remarks>
    /// The document is laid out when the enumeration starts (the <c>beforeprint</c> event is fired then), and it is being
    /// printed until the enumerator is disposed (the <c>afterprint</c> event is fired then): until then, do not change the
    /// document, run its event loop or dispose its browsing context.
    /// </remarks>
    /// <param name="document">The document, which must be the active document of a browsing context.</param>
    /// <param name="printOptions">The page size and the default margins, or null for <see cref="PrintOptions.Default"/>.</param>
    /// <param name="options">The options of the images (the device pixel ratio, the omission of the white paper), or null for the default options.</param>
    /// <returns>One image per page, of the size of its page box in device pixels. The caller owns them.</returns>
    /// <exception cref="InvalidOperationException">The document is not rendered (it has no browsing context), it is already being printed, or it has more pages than <see cref="PrintOptions.MaxPages"/>.</exception>
    public static IEnumerable<Image<Rgba32>> EnumeratePages(this Document document, PrintOptions? printOptions = null, ScreenshotOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.BrowsingContext is null)
            throw new InvalidOperationException("The document is not rendered: it is not the active document of a browsing context.");

        return EnumeratePagesIterator(document, printOptions, options);
    }

    private static IEnumerable<Image<Rgba32>> EnumeratePagesIterator(Document document, PrintOptions? printOptions, ScreenshotOptions? options)
    {
        using var steps = document.StartPrintingSteps();
        using var session = document.BeginPrint(printOptions ?? PrintOptions.Default);
        session.FetchResources();
        foreach (var page in session.Paint(paper: options?.OmitBackground != true))
        {
            var (pixels, width, height) = Render(document, page, options, pool: null);
            yield return ImagingScreenshotExtensions.ToImage(pixels, width, height);
        }
    }

    /// <summary>Prints the active document of a browsing context and renders each page, encoded as PNG.</summary>
    /// <inheritdoc cref="RenderPages(BrowsingContext, PrintOptions?, ScreenshotOptions?)" path="/param"/>
    /// <inheritdoc cref="RenderPages(BrowsingContext, PrintOptions?, ScreenshotOptions?)" path="/exception"/>
    /// <returns>The bytes of the PNG image of each page.</returns>
    public static IReadOnlyList<byte[]> RenderPagesAsPng(this BrowsingContext browsingContext, PrintOptions? printOptions = null, ScreenshotOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(browsingContext);
        return RenderPagesAsPng(browsingContext.Document, printOptions, options);
    }

    /// <summary>Prints a document and renders each page, encoded as PNG.</summary>
    /// <inheritdoc cref="RenderPages(Document, PrintOptions?, ScreenshotOptions?)" path="/param"/>
    /// <inheritdoc cref="RenderPages(Document, PrintOptions?, ScreenshotOptions?)" path="/exception"/>
    /// <returns>The bytes of the PNG image of each page.</returns>
    public static IReadOnlyList<byte[]> RenderPagesAsPng(this Document document, PrintOptions? printOptions = null, ScreenshotOptions? options = null)
    {
        var pages = RenderPagePixels(document, printOptions, options);
        var result = new byte[pages.Count][];
        for (var i = 0; i < pages.Count; i++)
        {
            var (pixels, width, height) = pages[i];
            result[i] = ImagingScreenshotExtensions.EncodePng(pixels, width, height);
        }

        return result;
    }

    private static List<(byte[] Pixels, int Width, int Height)> RenderPagePixels(Document document, PrintOptions? printOptions, ScreenshotOptions? options)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.BrowsingContext is null)
            throw new InvalidOperationException("The document is not rendered: it is not the active document of a browsing context.");

        return document.RunPrintingSteps(() =>
        {
            using var session = document.BeginPrint(printOptions ?? PrintOptions.Default);
            session.FetchResources();
            return RenderPages(document, session, options);
        });
    }

    /// <summary>Renders the pages of a document being printed (the pages are laid out when the layout is out of date).</summary>
    /// <remarks>With a <paramref name="pool"/>, the arrays are rented from it (they can be longer than the pixels): the caller returns them.</remarks>
    internal static List<(byte[] Pixels, int Width, int Height)> RenderPages(Document document, PrintSession session, ScreenshotOptions? options, System.Buffers.ArrayPool<byte>? pool = null)
    {
        var pages = session.Paint(paper: options?.OmitBackground != true);
        var result = new List<(byte[] Pixels, int Width, int Height)>(pages.Count);
        foreach (var page in pages)
        {
            result.Add(Render(document, page, options, pool));
        }

        return result;
    }

    private static (byte[] Pixels, int Width, int Height) Render(Document document, PrintedPage page, ScreenshotOptions? options, System.Buffers.ArrayPool<byte>? pool)
        => ImagingScreenshotExtensions.Render(document, page.DisplayList, new PhysicalRect(0, 0, page.Size.Width, page.Size.Height), options, pool);
}
