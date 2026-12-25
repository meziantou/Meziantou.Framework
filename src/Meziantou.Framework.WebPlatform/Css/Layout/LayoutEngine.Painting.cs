using Meziantou.Framework.WebPlatform.Css.Cascade;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Rendering;

namespace Meziantou.Framework.WebPlatform.Css.Layout;

// The painting of the document (see Painter): the display list of the viewport, painted lazily and cached until the layout
// (which changes with the styles, including the paint-only properties), the DOM or the scroll positions change.
internal sealed partial class LayoutEngine
{
    private DisplayList? _displayList;

    // The timestamp (of the clock of the event loop) of the next frame of an animated image of the display list, or null
    private long? _displayListNextFrame;
    private int _displayListLayoutVersion = -1;
    private int _displayListPaintVersion = -1;
    private int _displayListDomVersion = -1;
    private DisplayColor _displayListBaseColor;
    private int _paintVersion;

    /// <summary>Whether the content outside of the viewport is not in <see cref="_displayList"/>.</summary>
    private bool _isDisplayListCulled;

    /// <summary>The changes of <see cref="_paintVersion"/> that are not a scroll, and the ones that are not a scroll of the viewport.</summary>
    private int _contentPaintVersion;
    private int _documentPaintVersion;

    /// <summary>The version of the document whose paints were found by the last <see cref="OnPaintTimingMarked"/>.</summary>
    private (int Layout, int Paint, int Dom)? _paintTimingVersion;

    private ViewportPaintOrder? _viewportPaintOrder;
    private (int Paint, int Dom) _viewportPaintOrderVersion;

    /// <summary>
    /// The painting order of the last painting of the viewport, which the next one uses when only scroll positions changed since, or
    /// null. It is not kept when a layout replaces the fragments.
    /// </summary>
    internal ViewportPaintOrder? ViewportPaintOrder
    {
        get
        {
            if (_viewportPaintOrder is not { } order)
                return null;

            var version = order.DependsOnViewportScrollPosition ? _paintVersion : order.DependsOnScrollPositions ? _documentPaintVersion : _contentPaintVersion;
            return _viewportPaintOrderVersion == (version, _document.DomVersion) ? order : null;
        }

        set
        {
            _viewportPaintOrder = value;
            _viewportPaintOrderVersion = (value is null ? 0 : value.DependsOnViewportScrollPosition ? _paintVersion : value.DependsOnScrollPositions ? _documentPaintVersion : _contentPaintVersion, _document.DomVersion);
        }
    }

    /// <summary>The number of times the document was painted (for the tests and the diagnostics).</summary>
    public int PaintCount { get; private set; }

    /// <summary>
    /// Whether the last painting of the viewport of the document contains content that a script of another document must not read:
    /// an image that is not CORS-same-origin, or a nested document that does (see <see cref="Painter.PaintCanvasDrawable"/>).
    /// </summary>
    internal bool PaintsCrossOriginContent { get; set; }

    /// <summary>
    /// The number of items of the painting order of the last painting of the document, the initial capacity of the list of the next
    /// one: a repaint usually has about as many items, so the list does not grow by copies. The list is not kept between paintings,
    /// so a document that shrinks only allocates a list larger than needed for one painting.
    /// </summary>
    internal int LastPaintOrderCount { get; set; }

    /// <summary>
    /// The number of ancestors walked by the last painting of the document to find the positions, the clips and the stacking contexts of
    /// its boxes: it is proportional to the number of boxes, however deeply they are nested (for the tests and the diagnostics).
    /// </summary>
    internal long LastPaintWalkedAncestorCount { get; set; }

    /// <summary>
    /// Returns the display list of the viewport of the document (https://drafts.csswg.org/css2/#painting): the layout is computed
    /// when it is out of date, and the document is painted again only when the layout or the scroll positions changed since the
    /// last painting. Returns null when the document is not rendered.
    /// </summary>
    /// <param name="wholeDocument">
    /// Whether the content outside of the viewport is painted too. By default, the display list may not have it: its size and the
    /// time to paint it do not depend on the size of the document.
    /// </param>
    public DisplayList? GetDisplayList(bool wholeDocument = false)
    {
        // https://drafts.csswg.org/css-view-transitions-1/#document-rendering-suppression-for-view-transitions: the document is not
        // rendered while the update callback of a view transition runs: the frame painted when the old state was captured is displayed
        if (_displayList is not null && _document.ViewTransitionRenderingSuppressed)
            return _displayList;

        if (EnsureLayout() is null)
            return GetEmptyCanvasDisplayList();

        DetermineInitialContentRelevancy();

        // The painting reads the styles and the fragments of the layout it paints: a change of a version (e.g. the version of
        // the style sheets of the document) in the middle of the painting would start a new generation of styles, and the parts of the
        // painting that read the fragments of an element (e.g. the content of a foreignObject element) would lay the document
        // out again and paint the fragments of two layouts. The updates of the styles are suspended, and the layout is brought
        // up to date with the generation of styles that is painted (the steps that follow a layout may have started a new one)
        using var suspension = _document.GetStyleEngine().SuspendUpdates();
        if (EnsureLayout() is not { } root)
            return GetEmptyCanvasDisplayList();

        // The colors are converted to the gamut of the surface when they are painted: the document painted for another gamut than
        // sRGB (DisplayColor.PaintForGamut, e.g. an SVG image drawn on a Display P3 canvas) is not cached
        if (DisplayColor.PaintedGamut != RenderingColorSpace.Srgb)
            return Painter.Paint(this, _document, root, ViewportScrollState.Offset, GetCanvasBaseColor(), _isCaretBlinkedOff, out _, out _);

        // A change of the DOM that changes neither the styles nor the layout can change the painting (e.g. an attribute of a filter
        // primitive or of the content of a mask element, which have no box)
        // The display list shows the frames of the animated images of a time: it is painted again when one of them changed
        var clock = _document.EventLoop?.TimeProvider;
        var animationChanged = _displayListNextFrame is { } nextFrame && clock is not null && clock.GetTimestamp() >= nextFrame;
        var baseColor = GetCanvasBaseColor();
        wholeDocument |= NeedsWholeDocumentForPaintTiming;
        if (_displayList is null || (wholeDocument && _isDisplayListCulled) || animationChanged || _displayListLayoutVersion != _fragmentIndexVersion || _displayListPaintVersion != _paintVersion || _displayListDomVersion != _document.DomVersion
            || _displayListBaseColor != baseColor)
        {
            _displayListBaseColor = baseColor;
            _displayList = Painter.Paint(this, _document, root, ViewportScrollState.Offset, baseColor, _isCaretBlinkedOff, out var nextFrameDelay, out var hasAnimatedCaret, wholeDocument ? null : GetViewportRect());
            _isDisplayListCulled = !wholeDocument;
            _displayListNextFrame = nextFrameDelay is { } delay && clock is not null ? clock.GetTimestamp() + (long)Math.Ceiling(delay / 1000 * clock.TimestampFrequency) : null;
            _displayListHasAnimatedCaret = hasAnimatedCaret;
            _displayListLayoutVersion = _fragmentIndexVersion;
            _displayListPaintVersion = _paintVersion;
            _displayListDomVersion = _document.DomVersion;
            PaintCount++;
        }

        // The caret blinks while it is painted
        if (_displayListHasAnimatedCaret)
        {
            _caretBlinkPainted = true;
            ScheduleCaretBlink();
        }

        return _displayList;
    }

    /// <summary>
    /// Paints the viewport of the document, nested in a drawable element of a canvas of the document that embeds it, for the
    /// snapshot of that element (see <see cref="Painter.PaintWithoutCrossOriginContent"/>), without caching the display list:
    /// the content that the scripts must not read is left out. Returns null when the document is not rendered.
    /// </summary>
    /// <param name="paintsCrossOriginContent">Whether the painting still contains content that the scripts must not read.</param>
    internal DisplayList? PaintWithoutCrossOriginContent(out bool paintsCrossOriginContent)
    {
        // The frame displayed while the rendering is suppressed by a view transition is the display list painted before: it cannot be read
        if (_displayList is not null && _document.ViewTransitionRenderingSuppressed)
        {
            paintsCrossOriginContent = true;
            return _displayList;
        }

        paintsCrossOriginContent = false;
        if (EnsureLayout() is null)
            return GetEmptyCanvasDisplayList();

        DetermineInitialContentRelevancy();
        using var suspension = _document.GetStyleEngine().SuspendUpdates();
        if (EnsureLayout() is not { } root)
            return GetEmptyCanvasDisplayList();

        return Painter.PaintWithoutCrossOriginContent(this, _document, root, ViewportScrollState.Offset, GetCanvasBaseColor(), _isCaretBlinkedOff, out paintsCrossOriginContent);
    }

    // ----------------------------------------------------------------------------------------------------------------
    // The frame of the rendering update that fires paint events (https://github.com/WICG/html-in-canvas): "DOM changes made in
    // the paint event will not show up until the subsequent rendering update", but the drawings on the canvases do. The frame is
    // painted before the events, and it is the one of the screenshots until the next rendering update, or until another change.
    // ----------------------------------------------------------------------------------------------------------------

    private (DisplayList Content, List<LiveCanvasImage> Canvases)? _frame;
    private (int Layout, int Paint, int Dom, DisplayColor BaseColor) _framePaintedVersion;
    private (int Dom, int ElementState, int StyleSheets, int Paint) _frameVersion;
    private bool _isFrameDisplayed;

    private (int Dom, int ElementState, int StyleSheets, int Paint) GetFrameVersion() => (_document.DomVersion, _document.ElementStateVersion, _document.StyleSheetsVersion, _paintVersion);

    /// <summary>Paints the frame of the current rendering update, before its paint events are fired.</summary>
    public void PaintFrameBeforePaintEvents()
    {
        _isFrameDisplayed = false;
        if (_document.RenderingBackend is null || _document.ViewTransitionRenderingSuppressed || EnsureLayout() is null)
        {
            _frame = null;
            return;
        }

        DetermineInitialContentRelevancy();
        using var suspension = _document.GetStyleEngine().SuspendUpdates();
        if (EnsureLayout() is not { } root)
        {
            _frame = null;
            return;
        }

        // (an animated image is at the frame of the last painting: it is painted again)
        var version = (_fragmentIndexVersion, _paintVersion, _document.DomVersion, GetCanvasBaseColor());
        if (_frame is null || _displayListNextFrame is not null || _framePaintedVersion != version)
        {
            var canvases = new List<LiveCanvasImage>();
            _frame = (Painter.PaintFrame(this, _document, root, ViewportScrollState.Offset, version.Item4, _isCaretBlinkedOff, canvases), canvases);
            _framePaintedVersion = version;
        }

        _frameVersion = GetFrameVersion();
    }

    /// <summary>
    /// The paint events of the rendering update were fired: when they changed the document, the frame painted before them is
    /// displayed, and the changes are displayed by the next rendering update. Returns whether they changed it.
    /// </summary>
    public bool DisplayFrameAfterPaintEvents()
    {
        var version = GetFrameVersion();
        _isFrameDisplayed = _frame is not null && _frameVersion != version;
        _frameVersion = version;
        return _isFrameDisplayed;
    }

    /// <summary>A rendering update displays the current state of the document.</summary>
    public void EndFrame() => _isFrameDisplayed = false;

    /// <summary>
    /// Paints the document for a screenshot, without caching the display list: over a transparent canvas instead of the color
    /// of the canvas of a top-level document (<paramref name="transparentCanvas"/>: the backgrounds of the document are
    /// painted), and the whole scrolling area of the viewport from the origin of the document instead of the viewport
    /// (<paramref name="fullPage"/>: the layout does not change, so the fixed positioned elements are painted where they are in
    /// the document at the current scroll position, and the scrollbars of the viewport are not painted). Without option, returns
    /// <see cref="GetDisplayList"/> (with the content outside of the viewport when <paramref name="wholeDocument"/> is set), or the frame of the last rendering update when its paint events changed the document. Returns null when the document is not rendered.
    /// The content outside of the scrollport is clipped, unless the screenshot is the one of an <paramref name="area"/> that is not in the viewport.
    /// </summary>
    public DisplayList? PaintScreenshot(bool transparentCanvas, bool fullPage, bool wholeDocument = false, PhysicalRect? area = null)
    {
        if (!transparentCanvas && !fullPage)
        {
            if (_isFrameDisplayed && _frame is { } frame && _frameVersion == GetFrameVersion() && DisplayColor.PaintedGamut == RenderingColorSpace.Srgb && _document.RenderingBackend is { } backend)
                return LiveCanvasImage.Draw(frame.Content, frame.Canvases, canvas => (canvas.GetDisplayedImage(backend, out var opaque), opaque));

            if (!IsOutsideOfViewport())
                return GetDisplayList(wholeDocument);
        }

        if (EnsureLayout() is null)
            return GetEmptyCanvasDisplayList(transparentCanvas ? DisplayColor.Transparent : GetCanvasBaseColor());

        DetermineInitialContentRelevancy();
        using var suspension = _document.GetStyleEngine().SuspendUpdates();
        if (EnsureLayout() is not { } root)
            return GetEmptyCanvasDisplayList(transparentCanvas ? DisplayColor.Transparent : GetCanvasBaseColor());

        var baseColor = transparentCanvas ? DisplayColor.Transparent : GetCanvasBaseColor();
        if (!fullPage)
            return Painter.Paint(this, _document, root, ViewportScrollState.Offset, baseColor, _isCaretBlinkedOff, out _, out _, wholeDocument ? null : GetViewportRect(), paintsOutsideOfViewport: IsOutsideOfViewport());

        return Painter.PaintFullPage(this, _document, root, GetFullPageSize(), baseColor, _isCaretBlinkedOff);

        bool IsOutsideOfViewport()
        {
            var environment = _document.GetStyleEngine().Environment;
            return area is { } rect && (rect.Left < 0 || rect.Top < 0 || rect.Right > environment.Width || rect.Bottom > environment.Height);
        }
    }

    /// <summary>
    /// Returns the size of the document painted by a full page screenshot: the scrolling area of the viewport from the origin of
    /// the document, rounded to integers as <c>scrollWidth</c> and <c>scrollHeight</c> of the scrolling element (as the full page
    /// screenshots of Playwright), at least the size of the viewport.
    /// </summary>
    public PhysicalSize GetFullPageSize()
    {
        var environment = _document.GetStyleEngine().Environment;
        var area = ViewportScrollState.ScrollingArea;
        return new PhysicalSize(Math.Max(environment.Width, Math.Round(area.Right, MidpointRounding.AwayFromZero)), Math.Max(environment.Height, Math.Round(area.Bottom, MidpointRounding.AwayFromZero)));
    }

    // ----------------------------------------------------------------------------------------------------------------
    // The blinking of the caret (https://drafts.csswg.org/css-ui-4/#caret-animation, ViewportOptions.CaretBlinkInterval): a
    // state of the document toggled by a timer of the event loop, not a function of the time of the painting, so that what is
    // painted only depends on the tasks that the event loop ran. The timer runs while the display list is requested: it stops
    // (the caret being displayed) when the document was not painted during a phase.
    // ----------------------------------------------------------------------------------------------------------------

    private bool _displayListHasAnimatedCaret;
    private bool _isCaretBlinkedOff;
    private bool _caretBlinkPainted;
    private bool _caretBlinkScheduled;
    private int _caretBlinkGeneration;

    /// <summary>The time during which a blinking caret is displayed, then hidden, or null when the caret does not blink.</summary>
    private TimeSpan? CaretBlinkInterval
    {
        get
        {
            var interval = (_document.BrowsingContext?.Top.Viewport ?? Dom.ViewportOptions.Default).CaretBlinkInterval;
            return interval > TimeSpan.Zero ? interval : null;
        }
    }

    private void ScheduleCaretBlink()
    {
        if (_caretBlinkScheduled || CaretBlinkInterval is not { } interval || _document.EventLoop is not { } eventLoop)
            return;

        _caretBlinkScheduled = true;
        var generation = _caretBlinkGeneration;
        eventLoop.QueueTimer(interval, () =>
        {
            if (generation != _caretBlinkGeneration)
                return;

            _caretBlinkScheduled = false;
            if (!_caretBlinkPainted || !_document.IsFullyActive)
            {
                // Nothing displayed the caret during the phase: the blinking stops
                if (_isCaretBlinkedOff)
                {
                    _isCaretBlinkedOff = false;
                    InvalidateCaretPaint();
                }

                return;
            }

            _caretBlinkPainted = false;
            _isCaretBlinkedOff = !_isCaretBlinkedOff;
            InvalidateCaretPaint();
            ScheduleCaretBlink();
        });
    }

    /// <summary>Marks the painting of the document as out of date, and the one of the documents that paint it in an embedding element.</summary>
    private void InvalidateCaretPaint()
    {
        InvalidatePaint();
        for (var container = _document.BrowsingContext?.Parent; container is not null; container = container.Parent)
        {
            container.Document.InvalidatePaint();
        }
    }

    /// <summary>
    /// Called when the caret of the document may have changed (the selection, the selection of a text control, the focused
    /// area, the system focus): the document is painted again, and the blinking starts again with the caret displayed, as in
    /// the browsers (the caret does not disappear while the user moves it).
    /// </summary>
    public void OnCaretChanged()
    {
        InvalidateCaretPaint();
        _isCaretBlinkedOff = false;
        if (_caretBlinkScheduled)
        {
            _caretBlinkGeneration++;
            _caretBlinkScheduled = false;
            ScheduleCaretBlink();
        }
    }

    /// <summary>
    /// Returns the display list of the viewport of a document of a browsing context that has no document element: the viewport
    /// only shows the canvas, which has no background (https://drafts.csswg.org/css-backgrounds-3/#special-backgrounds), or null
    /// when the document is not rendered.
    /// </summary>
    private DisplayList? GetEmptyCanvasDisplayList() => GetEmptyCanvasDisplayList(GetCanvasBaseColor());

    private DisplayList? GetEmptyCanvasDisplayList(DisplayColor baseColor)
    {
        if (_document.DocumentElement is not null || _document.BrowsingContext is null || !_document.IsFullyActive)
            return null;

        var builder = new DisplayListBuilder();
        if (!baseColor.IsTransparent)
        {
            builder.Add(new DrawPaintItem(new DisplayPaint(baseColor)));
        }

        var environment = _document.GetStyleEngine().Environment;
        return builder.ToDisplayList(new PhysicalSize(environment.Width, environment.Height));
    }

    /// <summary>
    /// Returns the color the canvas of the document is drawn over: the canvas color of its color scheme for a top-level document
    /// (white, the default background of the browsers, or a dark color for a dark color scheme); a nested document is transparent,
    /// unless its color scheme is not the used color scheme of the element that embeds it
    /// (https://drafts.csswg.org/css-color-adjust-1/#color-scheme-effect: "the embedded document's canvas [...] must be opaque", so
    /// a dark document is readable in a light page; as in the browsers, the initial about:blank document stays transparent).
    /// </summary>
    internal DisplayColor GetCanvasBaseColor()
    {
        if (_document.BrowsingContext is { Parent: null })
            return Painter.GetCanvasBaseColor(_document);

        if (_document is { IsInitialAboutBlank: false, BrowsingContext.Container: { } container, DocumentElement: { } rootElement } && ComputedStyleDeclarations.IsBeingRendered(container)
            && CssValueComputer.GetUsedColorScheme(_document.GetStyleEngine().GetStyle(rootElement)) != CssValueComputer.GetUsedColorScheme(container.NodeDocument.GetStyleEngine().GetStyle(container)))
        {
            return Painter.GetCanvasBaseColor(_document);
        }

        return DisplayColor.Transparent;
    }

    /// <summary>Marks the painting as out of date after a change that does not change the layout (e.g. a scroll position).</summary>
    public void InvalidatePaint()
    {
        _paintVersion++;
        _contentPaintVersion++;
        _documentPaintVersion++;
    }

    /// <summary>Marks the painting as out of date after a change of a scroll position: the painting order and the extent of the boxes are the same.</summary>
    private void InvalidatePaintAfterScroll(ScrollState state)
    {
        _paintVersion++;
        if (!state.IsViewport)
        {
            _documentPaintVersion++;
        }
    }

    /// <summary>Returns the viewport of the document in its coordinates, with the gutters of its scrollbars: the area of its display list.</summary>
    private PhysicalRect GetViewportRect()
    {
        var environment = _document.GetStyleEngine().Environment;
        var size = _root!.Size;
        return new PhysicalRect(0, 0, Math.Max(size.Width, environment.Width), Math.Max(size.Height, environment.Height));
    }

    /// <summary>
    /// Whether the paint timing needs the content outside of the viewport: the first paints of the texts are the ones in the
    /// scrolling area of the document (see <see cref="ContentfulPaintScanner"/>). A scroll of the viewport paints none of them for the
    /// first time.
    /// </summary>
    private bool NeedsWholeDocumentForPaintTiming => _document.IsTrackingPaintTiming && _paintTimingVersion != (_fragmentIndexVersion, _documentPaintVersion, _document.DomVersion);

    /// <summary>Called when the paint timing found the paints of the display list of the document.</summary>
    internal void OnPaintTimingMarked() => _paintTimingVersion = (_fragmentIndexVersion, _documentPaintVersion, _document.DomVersion);
}
