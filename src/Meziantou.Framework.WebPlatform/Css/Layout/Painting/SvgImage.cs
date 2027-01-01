using Meziantou.Framework.WebPlatform.Css.Om;
using Meziantou.Framework.WebPlatform.Css.Values;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Rendering;
using Meziantou.Framework.WebPlatform.Scripting;

namespace Meziantou.Framework.WebPlatform.Css.Layout;

/// <summary>
/// An SVG image (an <c>img</c> element, a CSS image or an SVG <c>image</c> element referencing an SVG document,
/// https://svgwg.org/svg2-draft/conform.html#secure-animated-mode): the document is parsed once, in its own isolated
/// <see cref="Document"/> without browsing context (no script runs, no external resource is fetched: only the <c>data:</c> URLs
/// of its images), and it is laid out and painted by the same pipeline as the other documents, with a viewport of the size the
/// image is drawn at (the concrete object size, https://drafts.csswg.org/css-images-3/#concrete-size-resolution). The link
/// parameters passed by the element that draws the image (https://drafts.csswg.org/css-link-params-1/#multiple) are the custom
/// environment variables of the document. The display lists of the last sizes and parameters are cached, for each gamut the
/// colors are converted to (<see cref="DisplayColor.PaintForGamut"/>: the image drawn on a Display P3 canvas keeps its colors
/// outside of sRGB).
/// </summary>
internal sealed class SvgImage
{
    /// <summary>The maximum depth of the SVG images that contain SVG images (the deeper images are not painted).</summary>
    private const int MaxDepth = 4;

    private const int MaxCachedSizes = 8;

    private readonly List<(PhysicalSize Size, string ColorScheme, string? PreserveAspectRatio, double Zoom, CssLinkParameterValues? LinkParameters, RenderingColorSpace? Gamut, DisplayList? List)> _displayLists = [];

    private readonly string _hostColorScheme;
    private string? _rootPreserveAspectRatio;

    private readonly (TimeProvider Clock, long Start)? _animationClock;
    private double? _animationTime;
    private bool _needsFrames;

    private SvgImage(Document document, RenderingBackend? backend, DecodedImageCache? decodedImages, MediaEnvironment environment, IReadOnlyList<string> languages, int depth, (TimeProvider Clock, long Start)? animationClock)
    {
        _animationClock = animationClock;
        Document = document;
        _hostColorScheme = environment.PrefersColorScheme;
        Backend = backend;
        DecodedImages = decodedImages;
        Environment = environment;
        Languages = languages;
        Depth = depth;
    }

    /// <summary>The document of the image.</summary>
    public Document Document { get; }

    /// <summary>The rendering backend of the document that uses the image (the images of the image are decoded by it).</summary>
    public RenderingBackend? Backend { get; }

    /// <summary>The decoded images of the page of the document that uses the image.</summary>
    public DecodedImageCache? DecodedImages { get; }

    /// <summary>The environment of the document of the image: the size of its viewport, and the preferences of the document that uses it.</summary>
    public MediaEnvironment Environment { get; private set; }

    /// <summary>The preferred languages of the user, the ones of the document that uses the image.</summary>
    public IReadOnlyList<string> Languages { get; }

    /// <summary>The number of SVG images that contain this one (0 for an image of a document that is not an image).</summary>
    public int Depth { get; }

    /// <summary>
    /// The zoom of the element that draws the image being painted: the lengths of the host coordinate space of the image (the strokes
    /// of <c>vector-effect: non-scaling-stroke</c>) are multiplied by it, as the image is laid out at its zoomed size.
    /// </summary>
    public double Zoom { get; private set; } = 1;

    /// <summary>
    /// The natural dimensions of the image (https://svgwg.org/svg2-draft/coords.html#SizingSVGInCSS): the width and the height of
    /// its root svg element, and its aspect ratio.
    /// </summary>
    public ImageNaturalSize NaturalSize { get; private set; }

    /// <summary>
    /// Returns the SVG image of an image resource used by a document, parsed the first time; null when the image is not an SVG
    /// image, its bytes were not kept (no rendering backend), it is not a well-formed SVG document, or it is nested too deeply.
    /// </summary>
    public static SvgImage? Get(PaintImage image, Document host)
    {
        if (!image.IsSvg || image.Data.IsEmpty || image.SvgImageFailed)
            return null;

        if (image.SvgImage is { } cached)
            return cached;

        var depth = host.SvgImage is { } hostImage ? hostImage.Depth + 1 : 0;
        if (depth > MaxDepth)
            return null;

        var hostEnvironment = host.GetStyleEngine().Environment;
        var environment = new MediaEnvironment
        {
            DevicePixelRatio = hostEnvironment.DevicePixelRatio,
            MediaType = hostEnvironment.MediaType,
            PrefersColorScheme = hostEnvironment.PrefersColorScheme,
            PrefersReducedMotion = hostEnvironment.PrefersReducedMotion,
            PrefersReducedTransparency = hostEnvironment.PrefersReducedTransparency,
            PrefersContrast = hostEnvironment.PrefersContrast,
            ForcedColors = hostEnvironment.ForcedColors,
            ForcedColorsPalette = hostEnvironment.ForcedColorsPalette,
            DeviceWidth = hostEnvironment.DeviceWidth,
            DeviceHeight = hostEnvironment.DeviceHeight,
            ScriptingEnabled = false,
        };

        Document document;
        try
        {
            var text = System.Text.Encoding.UTF8.GetString(image.Data.Span);
            if (text.Length > 0 && text[0] == '\uFEFF')
            {
                text = text[1..];
            }

            // The XML parser parses the document synchronously; the document has no browsing context: it runs no script and fetches
            // nothing. The fragment directive of the URL (the link parameters, https://drafts.csswg.org/css-link-params-1/#url-frag)
            // is not part of the URL of the document (https://wicg.github.io/scroll-to-text-fragment/#remove-the-fragment-directive)
            var url = image.Url.Length > 0 ? CssLinkParameters.RemoveFragmentDirective(image.Url) : "about:blank";
            document = XmlDocumentParser.ParseDocument(text, new XmlParserOptions { Url = url, ContentType = "image/svg+xml" });
        }
        catch (Exception)
        {
            // The image did not fail when the operation is interrupted
            RunningScript.CheckInterrupt();
            image.SvgImageFailed = true;
            return null;
        }

        if (document.DocumentElement is not SvgSvgElement root)
        {
            image.SvgImageFailed = true;
            return null;
        }

        var result = new SvgImage(document, host.RenderingBackend, host.DecodedImages, environment, Svg.SvgConditionalProcessing.GetUserLanguages(host), depth, image.AnimationClock)
        {
            NaturalSize = ImageHeaders.GetSvgNaturalSize(root.GetAttributeValue("width"), root.GetAttributeValue("height"), root.GetAttributeValue("viewBox")),
        };

        // The view of the fragment of the URL of the image (svgView(), the id of a view element) overrides the viewBox and the
        // preserveAspectRatio of the root
        var view = Svg.SvgViewSpec.Get(document);
        result._rootPreserveAspectRatio = view?.PreserveAspectRatio ?? root.GetAttributeValue("preserveAspectRatio") ?? "";
        if (view?.ViewBox is not null)
        {
            result.NaturalSize = ImageHeaders.GetSvgNaturalSize(root.GetAttributeValue("width"), root.GetAttributeValue("height"), view.ViewBox);
        }

        // As in the browsers, an image with a natural width and height but without viewBox is scaled to the size it is drawn at: a
        // viewBox of its natural size is synthesized (https://github.com/w3c/svgwg/issues/876). As in Gecko, it is synthesized per
        // axis for the other images (see SynthesizeViewBox)
        if (!root.HasAttribute("viewBox") && view?.ViewBox is null)
        {
            result._synthesizesViewBox = true;
        }

        document.SvgImage = result;
        image.SvgImage = result;

        // The images of the image (data: URLs only) are loaded now that the document is the document of an image
        foreach (var imageElement in document.Descendants().OfType<SvgImageElement>().ToList())
        {
            imageElement.LoadImageOfSvgImage();
        }

        return result;
    }

    /// <summary>
    /// Samples the SVG animations (SMIL) of the image at a position of its timeline, which begins when the image is available, as
    /// the one of the animated raster images (https://svgwg.org/svg2-draft/conform.html#secure-animated-mode). Returns the delay in
    /// milliseconds until its next frame, or null when its animations are over or it has none.
    /// </summary>
    /// <param name="playback">The position of the animation of the element that displays the image, or null for the timeline shared by the elements.</param>
    public double? Animate(ImageAnimationPlayback? playback)
    {
        if (_animationClock is not var (clock, start) || Document.SmilOrNull is not { } animations)
            return null;

        var position = playback?.Position ?? clock.GetElapsedTime(start).TotalMilliseconds;

        // The values do not change after the end of the animations
        if (_animationTime is not { } time || position < time || (position > time && _needsFrames))
        {
            _animationTime = position;
            _needsFrames = animations.SeekImage(position);
            _displayLists.Clear();
        }

        return _needsFrames && playback is not { IsPlaying: false } ? FrameDuration : null;
    }

    /// <summary>The duration of a frame of the animations, in milliseconds.</summary>
    private const double FrameDuration = 1000d / 60;

    private bool _synthesizesViewBox;

    /// <summary>
    /// Synthesizes the viewBox of an image that has no viewBox for the size it is drawn at (https://github.com/w3c/svgwg/issues/249):
    /// in each axis, the size of the root when it is a length, or a percentage of the size of the image, else the size of the image.
    /// The content is stretched in each axis. Returns whether there is a viewBox: not when an axis is empty.
    /// </summary>
    private bool SynthesizeViewBox(Element root, PhysicalSize size)
    {
        var width = GetAxisSize("width", NaturalSize.Width, size.Width);
        var height = GetAxisSize("height", NaturalSize.Height, size.Height);
        if (!(width > 0) || !(height > 0) || (width == size.Width && height == size.Height))
        {
            root.RemoveAttribute("viewBox");
            return false;
        }

        root.SetAttribute("viewBox", string.Create(System.Globalization.CultureInfo.InvariantCulture, $"0 0 {width} {height}"));
        return true;

        double GetAxisSize(string attribute, double? naturalSize, double imageSize)
        {
            if (naturalSize is { } length)
                return length;

            // A negative size is an error: it is ignored
            var value = root.GetAttributeValue(attribute)?.Trim();
            return value is [.., '%'] && double.TryParse(value.AsSpan(0, value.Length - 1), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var percentage) && percentage >= 0
                ? imageSize * percentage / 100
                : imageSize;
        }
    }

    /// <summary>
    /// Rasterizes the image laid out in a viewport of a size in pixels (one pixel per CSS px) with a backend: the image drawn
    /// into a canvas pattern or an <c>ImageBitmap</c> (https://html.spec.whatwg.org/multipage/canvas.html#image-sources-for-2d-rendering-contexts).
    /// Returns null when the backend cannot create the bitmap.
    /// </summary>
    public RenderingImage? Rasterize(RenderingBackend backend, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(backend);
        if (width <= 0 || height <= 0)
            return null;

        using var surface = backend.CreateSurface(width, height, RenderingSurfaceOptions.Default);
        if (surface is null)
            return null;

        if (GetDisplayList(new PhysicalSize(width, height)) is { } list)
        {
            surface.Draw(list);
        }

        return surface.CreateSnapshot();
    }

    /// <summary>
    /// Returns the display list of the image drawn in a rectangle of a size (its viewport, in CSS px), or null when nothing is
    /// painted. The display list is in the coordinates of the viewport of the image (from (0, 0) to <paramref name="size"/>), not clipped.
    /// Its colors are converted to the gamut of the current <see cref="DisplayColor.PaintForGamut"/> scope (sRGB without scope).
    /// </summary>
    /// <param name="size">The size of the viewport of the image.</param>
    /// <param name="colorScheme">
    /// The used color scheme of the element that uses the image (<c>light</c> or <c>dark</c>): the value of the
    /// <c>prefers-color-scheme</c> media feature in the image (https://github.com/w3c/csswg-drafts/issues/7213), or null for the
    /// preference of the document that uses the image.
    /// </param>
    /// <param name="preserveAspectRatio">
    /// The preserveAspectRatio attribute of the SVG image element that draws the image, which replaces the one of the root of the
    /// image (https://svgwg.org/svg2-draft/embedded.html#ImageElement), or null.
    /// </param>
    /// <param name="zoom">The zoom of the element that draws the image (see <see cref="Zoom"/>).</param>
    /// <param name="linkParameters">
    /// The link parameters passed to the image by the element that draws it (https://drafts.csswg.org/css-link-params-1/#using), or null.
    /// </param>
    public DisplayList? GetDisplayList(PhysicalSize size, string? colorScheme = null, string? preserveAspectRatio = null, double zoom = 1, CssLinkParameterValues? linkParameters = null)
    {
        if (!(zoom > 0) || !double.IsFinite(zoom))
        {
            zoom = 1;
        }

        if (!(size.Width > 0) || !(size.Height > 0) || !double.IsFinite(size.Width) || !double.IsFinite(size.Height))
            return null;

        colorScheme ??= _hostColorScheme;
        var gamut = DisplayColor.PaintedGamut;
        foreach (var (cachedSize, cachedScheme, cachedPreserveAspectRatio, cachedZoom, cachedLinkParameters, cachedGamut, cachedList) in _displayLists)
        {
            if (cachedSize == size && cachedScheme == colorScheme && cachedPreserveAspectRatio == preserveAspectRatio && cachedZoom == zoom && Equals(cachedLinkParameters, linkParameters) && cachedGamut == gamut)
                return cachedList;
        }

        // The document is private to the image: the preserveAspectRatio of the image element is set on its root
        if (Document.DocumentElement is { } root)
        {
            var value = _synthesizesViewBox && SynthesizeViewBox(root, size) ? "none" : preserveAspectRatio ?? _rootPreserveAspectRatio ?? "";
            if ((root.GetAttributeValue("preserveAspectRatio") ?? "") != value)
            {
                if (value.Length == 0)
                {
                    root.RemoveAttribute("preserveAspectRatio");
                }
                else
                {
                    root.SetAttribute("preserveAspectRatio", value);
                }
            }
        }

        Environment = Environment with { Width = size.Width, Height = size.Height, PrefersColorScheme = colorScheme, LinkParameters = linkParameters };
        DisplayList? list;
        try
        {
            if (Zoom != zoom)
            {
                Zoom = zoom;
                Document.GetLayoutEngine().InvalidatePaint();
            }

            // The document of the image has no rendering opportunity: the steps of the rendering update that depend on its
            // layout run before it is painted (the proximity to the viewport of the elements with content-visibility: auto,
            // https://drafts.csswg.org/css-contain-2/#proximity-to-the-viewport, which skip their contents until it is determined)
            if (Document.GetStyleEngine().MayHaveContentVisibility())
            {
                Document.GetLayoutEngine().UpdateRendering();
            }

            list = Document.GetLayoutEngine().GetDisplayList(wholeDocument: true);
        }
        catch (Exception)
        {
            // The image did not fail when the operation is interrupted: it is painted by the next one
            RunningScript.CheckInterrupt();
            list = null;
        }

        if (_displayLists.Count >= MaxCachedSizes)
        {
            _displayLists.RemoveAt(0);
        }

        _displayLists.Add((size, colorScheme, preserveAspectRatio, zoom, linkParameters, gamut, list));
        return list;
    }
}
