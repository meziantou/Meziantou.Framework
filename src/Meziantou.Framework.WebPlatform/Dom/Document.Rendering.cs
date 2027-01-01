using Meziantou.Framework.WebPlatform.Rendering;

namespace Meziantou.Framework.WebPlatform.Dom;

public partial class Document
{
    /// <summary>
    /// The rendering backend of the browsing context of the document (<see cref="BrowsingContextOptions.RenderingBackend"/>), or of
    /// the document that uses the document as an SVG image, or null: nothing is rasterized.
    /// </summary>
    internal RenderingBackend? RenderingBackend => BrowsingContext is { } browsingContext ? browsingContext.Options.RenderingBackend : SvgImage?.Backend;

    /// <summary>The decoded images of the page of the document: the one of its top-level browsing context, or of the document that uses the document as an SVG image.</summary>
    internal DecodedImageCache? DecodedImages => BrowsingContext is { } browsingContext ? browsingContext.Top.DecodedImages : SvgImage?.DecodedImages;

    /// <summary>The SVG image whose document is this document (see <see cref="Css.Layout.SvgImage"/>), or null.</summary>
    internal Css.Layout.SvgImage? SvgImage { get; set; }

    /// <summary>
    /// The document with a browsing context that loaded this document as the external resource of a use element (see
    /// <see cref="SvgUseElement"/>), or null: it fetches the external resources of the use elements of this document.
    /// </summary>
    internal Document? SvgResourceHost { get; set; }

    /// <summary>The external resource documents loaded by the use elements of the document, or null.</summary>
    internal SvgResourceDocumentCache? SvgResourceDocuments { get; set; }

    /// <summary>The view of the fragment of the URL of the document (see <see cref="Svg.SvgViewSpec.Get"/>), for a version of the DOM.</summary>
    internal (int Version, string Fragment, Svg.SvgViewSpec? Spec)? SvgViewSpecCache { get; set; }

    /// <summary>The bounding boxes of the SVG elements of the document (see <see cref="Svg.SvgBoundingBoxCache.Get"/>), or null.</summary>
    internal Svg.SvgBoundingBoxCache? SvgBoundingBoxCache { get; set; }

    private HashSet<SvgForeignObjectElement>? _foreignObjects;
    private (int Version, HashSet<Element> Elements)? _foreignObjectAncestors;

    internal void AddForeignObject(SvgForeignObjectElement element) => (_foreignObjects ??= new(ReferenceEqualityComparer.Instance)).Add(element);

    internal void RemoveForeignObject(SvgForeignObjectElement element) => _foreignObjects?.Remove(element);

    /// <summary>
    /// Whether an SVG element is a connected <c>foreignObject</c> element or contains one in its SVG content: only these elements
    /// have an effect on the boxes of an <c>svg</c> element. The other elements of the document are not visited to find it.
    /// </summary>
    internal bool ContainsForeignObject(Element element)
    {
        if (_foreignObjects is null or { Count: 0 })
            return false;

        if (_foreignObjectAncestors is not { } ancestors || ancestors.Version != DomVersion)
        {
            var elements = new HashSet<Element>(ReferenceEqualityComparer.Instance);
            foreach (var foreignObject in _foreignObjects)
            {
                for (Node? node = foreignObject; node is SvgElement svgElement && elements.Add(svgElement); node = node.ParentNode)
                {
                }
            }

            _foreignObjectAncestors = ancestors = (DomVersion, elements);
        }

        return ancestors.Elements.Contains(element);
    }

    /// <summary>The number of resource documents between this document and the document that loaded them (0 for a document that is not a resource document).</summary>
    internal int SvgResourceDepth { get; set; }

    /// <summary>
    /// Returns the display list of the viewport of the document (see <see cref="Css.Layout.Painter"/>): the layout is computed
    /// when it is out of date, and the document is painted again only when its layout, its styles or its scroll positions
    /// changed. Returns null when the document is not rendered.
    /// </summary>
    internal DisplayList? GetDisplayList() => GetLayoutEngine().GetDisplayList();

    /// <summary>
    /// Paints the document for a screenshot (see <see cref="Css.Layout.LayoutEngine.PaintScreenshot"/>): over a transparent
    /// canvas, and the whole document instead of its viewport. The delegated ink trails of the window that did not expire are
    /// drawn over the document (https://wicg.github.io/ink-enhancement/, see <see cref="DelegatedInkTrailPresenter"/>). Returns
    /// null when the document is not rendered.
    /// </summary>
    /// <param name="transparentCanvas">Whether the canvas is transparent.</param>
    /// <param name="fullPage">Whether the whole document is painted from its origin.</param>
    /// <param name="wholeDocument">Whether the content outside of the viewport is painted too, for a screenshot of an area that is not in the viewport.</param>
    /// <param name="area">The area of the screenshot, in the coordinates of the viewport, when it may be outside of the viewport.</param>
    internal DisplayList? PaintScreenshot(bool transparentCanvas, bool fullPage, bool wholeDocument = false, Css.Layout.PhysicalRect? area = null)
    {
        var displayList = GetLayoutEngine().PaintScreenshot(transparentCanvas, fullPage, wholeDocument, area);
        if (displayList is null || RelevantWindow?.NavigatorOrNull?.InkOrNull is not { } ink)
            return displayList;

        return ink.AddInkTrails(displayList, fullPage);
    }

    /// <summary>Returns the size of the document painted by a full page screenshot, in CSS pixels (see <see cref="Css.Layout.LayoutEngine.GetFullPageSize"/>).</summary>
    internal Css.Layout.PhysicalSize GetFullPageSize()
    {
        GetLayoutEngine().EnsureLayout();
        return GetLayoutEngine().GetFullPageSize();
    }

    /// <summary>
    /// Creates the image the painting draws for an image resource: the encoded bytes of a raster image are kept only when the
    /// document has a rendering backend, which decodes them when the image is first drawn (without a backend, the display list
    /// draws an image without pixels, which the paint timing observes); the ones of an SVG image are always kept, as its document
    /// is painted by the library (see <see cref="Css.Layout.SvgImage"/>). The natural size is the one of
    /// <c>image-orientation: from-image</c>; an animated image is played from now, on the clock of the event loop of the document.
    /// </summary>
    /// <param name="url">The URL of the image.</param>
    /// <param name="naturalSize">The natural size of the image (read from its header).</param>
    /// <param name="data">The encoded bytes of the image.</param>
    /// <param name="mimeType">The MIME type essence of the resource, or null.</param>
    /// <param name="isCorsSameOrigin">Whether the resource is CORS-same-origin (<c>image-orientation: none</c> applies to it, and it does not taint the canvases).</param>
    internal PaintImage CreatePaintImage(string url, ImageNaturalSize naturalSize, ReadOnlyMemory<byte> data, string? mimeType, bool isCorsSameOrigin = true)
    {
        var isAnimated = ImageMetadata.IsAnimated(data.Span);
        if (RenderingBackend is null)
            return new(url, naturalSize.Width ?? 0, naturalSize.Height ?? 0, mimeType == "image/svg+xml" ? data : default, mimeType) { IsCorsSameOrigin = isCorsSameOrigin, ContentDpr = naturalSize.ContentDpr ?? 1, IsAnimated = isAnimated };

        var clock = EventLoop?.TimeProvider;
        return new(url, naturalSize.Width ?? 0, naturalSize.Height ?? 0, data, mimeType, ImageMetadata.GetExifOrientation(data.Span))
        {
            IsCorsSameOrigin = isCorsSameOrigin,
            ContentDpr = naturalSize.ContentDpr ?? 1,
            AnimationClock = clock is null ? null : (clock, clock.GetTimestamp()),
            IsAnimated = isAnimated,
            DecodedImages = DecodedImages,
        };
    }

    /// <summary>
    /// The timelines of the animated images of the elements whose <c>image-animation</c> is not <c>normal</c>, or null when no
    /// element had another value (see <see cref="Rendering.ImageAnimationTimelines"/>).
    /// </summary>
    internal ImageAnimationTimelines? ImageAnimationTimelines { get; private set; }

    /// <summary>Records the value of <c>image-animation</c> of a style the style engine of the document computed (see <see cref="Rendering.ImageAnimationTimelines.OnStyleComputed"/>).</summary>
    internal void OnImageAnimationStyleComputed(Css.Cascade.ComputedStyle style, Css.Cascade.ComputedStyle? beforeChange)
    {
        // The animated images are played on the clock of the event loop of a document with a rendering backend
        if (RenderingBackend is null || EventLoop?.TimeProvider is not { } clock)
            return;

        if (ImageAnimationTimelines is null)
        {
            if (style.GetComputedValue("image-animation") == "normal" || Rendering.ImageAnimationTimelines.GetMode(style) == ImageAnimationMode.NotRendered)
                return;

            ImageAnimationTimelines = new();
        }

        ImageAnimationTimelines.OnStyleComputed(style, beforeChange, clock);
    }

    private bool _mayHavePageColorSchemes;
    private bool _pageColorSchemesComputed;
    private string? _pageColorSchemes;

    /// <summary>
    /// The page's supported color schemes (https://html.spec.whatwg.org/multipage/semantics.html#meta-color-scheme): the content
    /// of the first <c>meta</c> element of the document whose name is <c>color-scheme</c> and whose content is a valid value of
    /// the <c>color-scheme</c> property (in lowercase), or null. They are the color schemes of <c>color-scheme: normal</c>
    /// (https://drafts.csswg.org/css-color-adjust-1/#valdef-color-scheme-normal).
    /// </summary>
    internal string? PageColorSchemes
    {
        get
        {
            if (!_mayHavePageColorSchemes)
                return null;

            if (!_pageColorSchemesComputed)
            {
                _pageColorSchemes = null;
                foreach (var node in Descendants())
                {
                    if (node is HtmlMetaElement meta && Infra.InfraAscii.EqualsIgnoreAsciiCase(meta.GetAttributeValue("name") ?? "", "color-scheme") && meta.GetAttributeValue("content") is { } content
                        && Css.Om.Css.Supports("color-scheme", content))
                    {
                        var value = Infra.InfraAscii.ToAsciiLowercase(content).Trim();
                        if (value is not ("normal" or "inherit" or "initial" or "unset" or "revert" or "revert-layer"))
                        {
                            _pageColorSchemes = value;
                        }

                        break;
                    }
                }

                _pageColorSchemesComputed = true;
            }

            return _pageColorSchemes;
        }
    }

    private bool _mayHaveViewportMeta;
    private bool _viewportMetaComputed;
    private Css.Layout.ViewportDescription? _viewportMeta;

    /// <summary>
    /// The content of the last <c>meta</c> element of the document whose name is <c>viewport</c>
    /// (https://drafts.csswg.org/css-viewport/#viewport-meta), parsed, or null. It sets the layout viewport and the scale of a
    /// top-level document on a mobile device (see <see cref="Css.Layout.MobileViewport"/>).
    /// </summary>
    internal Css.Layout.ViewportDescription? ViewportMeta
    {
        get
        {
            if (!_mayHaveViewportMeta)
                return null;

            if (!_viewportMetaComputed)
            {
                _viewportMeta = null;
                foreach (var node in Descendants())
                {
                    if (node is HtmlMetaElement meta && Infra.InfraAscii.EqualsIgnoreAsciiCase(meta.GetAttributeValue("name") ?? "", "viewport") && meta.GetAttributeValue("content") is { } content)
                    {
                        _viewportMeta = Css.Layout.MobileViewport.Parse(content);
                    }
                }

                _viewportMetaComputed = true;
            }

            return _viewportMeta;
        }
    }

    /// <summary>
    /// Returns the scale of the page of a top-level document on a mobile device (<see cref="ViewportOptions.IsMobile"/>, see
    /// <see cref="Css.Layout.MobileViewport.GetInitialScale"/>): the layout is computed when it is out of date. Returns 1 for
    /// the other documents.
    /// </summary>
    internal double GetPageScale()
    {
        if (BrowsingContext is not { Container: null } browsingContext || browsingContext.Top.Viewport is not { IsMobile: true } viewport || !IsFullyActive)
            return 1;

        var engine = GetLayoutEngine();
        engine.EnsureLayout();
        var layoutWidth = GetStyleEngine().Environment.Width;
        return Css.Layout.MobileViewport.GetInitialScale(ViewportMeta, viewport.Width, layoutWidth, engine.GetFullPageSize().Width);
    }

    /// <summary>
    /// Returns the pinch zoom of the user (see <see cref="UserInput.Pinch"/>): the factor by which the page scale is multiplied
    /// (1 when the page is not zoomed in), and the offset of the visual viewport in the layout viewport, in CSS pixels.
    /// </summary>
    internal (double Scale, Css.Layout.PhysicalOffset Offset) GetPinchZoom()
        => VisualViewportOrNull is { PinchScale: not 1 } visualViewport && IsFullyActive ? (visualViewport.PinchScale, visualViewport.PinchOffset) : (1, Css.Layout.PhysicalOffset.Zero);

    /// <summary>
    /// Called when a <c>meta</c> element is inserted in or removed from the document, or when its name or content changes: the
    /// page's supported color schemes and the viewport meta element are computed again.
    /// </summary>
    internal void InvalidatePageColorSchemes(HtmlMetaElement meta, string? oldName = null)
    {
        if (Infra.InfraAscii.EqualsIgnoreAsciiCase(meta.GetAttributeValue("name") ?? "", "viewport") || Infra.InfraAscii.EqualsIgnoreAsciiCase(oldName ?? "", "viewport"))
        {
            _mayHaveViewportMeta = true;
            _viewportMetaComputed = false;
        }

        if (!Infra.InfraAscii.EqualsIgnoreAsciiCase(meta.GetAttributeValue("name") ?? "", "color-scheme") && !Infra.InfraAscii.EqualsIgnoreAsciiCase(oldName ?? "", "color-scheme"))
            return;

        _mayHavePageColorSchemes = true;
        _pageColorSchemesComputed = false;
    }
}
