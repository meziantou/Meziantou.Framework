using Meziantou.Framework.WebPlatform.Css.Cascade;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Css.Om;

namespace Meziantou.Framework.WebPlatform.Dom;

public partial class Document
{
    /// <summary>Whether <see cref="RunPrintingSteps"/> is running (its print events included).</summary>
    private bool _isRunningPrintingSteps;

    /// <summary>The printing of the document in progress (see <see cref="BeginPrint"/>), or null.</summary>
    internal PrintSession? PrintSession { get; private set; }

    /// <summary>
    /// Starts the printing of the document (https://drafts.csswg.org/css-page-3/): until the session is disposed, the styles of
    /// the document are computed with the <c>print</c> media type by another style engine, and its layout is the paginated
    /// layout of another layout engine (see <see cref="Css.Layout.PrintSession"/>). The engines of the screen are kept as they
    /// are: the document is not styled nor laid out again when the printing ends, and no transition starts.
    /// </summary>
    /// <exception cref="InvalidOperationException">The document is already being printed.</exception>
    /// <exception cref="ArgumentException">The scale, the page ranges or the maximum number of pages of the options are invalid.</exception>
    internal PrintSession BeginPrint(PrintOptions options)
    {
        if (PrintSession is not null)
            throw new InvalidOperationException("The document is already being printed.");

        if (!(options.Scale is >= 0.1 and <= 2))
            throw new ArgumentException("The scale must be between 0.1 and 2.", nameof(options));

        if (options.MaxPages is <= 0)
            throw new ArgumentException("The maximum number of pages must be positive.", nameof(options));

        // (the page ranges are validated before the printing starts)
        _ = PrintSession.ParsePageRanges(options.PageRanges);

        var session = new PrintSession(this, options, _styleEngine, _layoutEngine);
        PrintSession = session;
        session.Start();
        return session;
    }

    /// <summary>
    /// Runs the printing steps of the document (https://html.spec.whatwg.org/multipage/timers-and-user-prompts.html#printing-steps):
    /// the <c>beforeprint</c> event is fired at the window of the document and of its descendant navigables, then the document
    /// is printed by <paramref name="print"/>, then the <c>afterprint</c> event is fired at the same windows, even when the
    /// printing fails. A listener of these events cannot print the document again.
    /// </summary>
    /// <exception cref="InvalidOperationException">The document is already being printed, or a <c>beforeprint</c> event listener made it inactive.</exception>
    internal T RunPrintingSteps<T>(Func<T> print)
    {
        using var steps = StartPrintingSteps();
        return print();
    }

    /// <summary>
    /// Starts the printing steps of the document (see <see cref="RunPrintingSteps"/>), which last until the returned object is
    /// disposed: the <c>beforeprint</c> event is fired now, and the <c>afterprint</c> event when it is disposed.
    /// </summary>
    /// <exception cref="InvalidOperationException">The document is already being printed, or a <c>beforeprint</c> event listener made it inactive.</exception>
    internal IDisposable StartPrintingSteps()
    {
        if (_isRunningPrintingSteps)
            throw new InvalidOperationException("The document is already being printed.");

        _isRunningPrintingSteps = true;
        var steps = new PrintingSteps(this, GetPrintEventTargets());
        try
        {
            steps.Start();

            // (a listener may have navigated away: the document may be kept in the back/forward cache, inactive)
            if (BrowsingContext is null || !IsFullyActive)
                throw new InvalidOperationException("The document is not rendered: it is no longer the active document of a browsing context.");

            return steps;
        }
        catch
        {
            steps.Dispose();
            throw;
        }
    }

    /// <summary>The printing steps in progress: they end when the object is disposed.</summary>
    private sealed class PrintingSteps(Document document, List<Window> windows) : IDisposable
    {
        private bool _started;
        private bool _disposed;

        public void Start()
        {
            FirePrintEvents(windows, "beforeprint");
            _started = true;
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            try
            {
                if (_started)
                {
                    FirePrintEvents(windows, "afterprint");
                }
            }
            finally
            {
                document._isRunningPrintingSteps = false;
            }
        }

        private static void FirePrintEvents(List<Window> windows, string type)
        {
            foreach (var window in windows)
            {
                if (window.Document.IsFullyActive)
                {
                    window.FireEvent(new Event(type));
                }
            }
        }
    }

    /// <summary>The windows of the document and of its descendant navigables, in tree order, which the print events are fired at.</summary>
    private List<Window> GetPrintEventTargets()
    {
        var result = new List<Window>();
        if (BrowsingContext is { } browsingContext && IsFullyActive)
        {
            foreach (var navigable in browsingContext.GetInclusiveDescendantNavigables())
            {
                if (navigable.Document.RelevantWindow is { } window)
                {
                    result.Add(window);
                }
            }
        }

        return result;
    }

    /// <summary>Replaces the style and layout engines of the document (the ones of the printing, or the screen ones when it ends).</summary>
    internal void SetEngines(StyleEngine? styleEngine, LayoutEngine? layoutEngine)
    {
        _styleEngine = styleEngine;
        _layoutEngine = layoutEngine;
    }

    /// <summary>Ends the printing of the document: the engines of the screen are used again.</summary>
    internal void EndPrint(PrintSession session, StyleEngine? styleEngine, LayoutEngine? layoutEngine)
    {
        if (!ReferenceEquals(PrintSession, session))
            return;

        PrintSession = null;
        SetEngines(styleEngine, layoutEngine);
    }

    /// <summary>Fetches the images and the font faces used by the styles of the printing (see <see cref="Css.Layout.PrintSession.FetchResources"/>).</summary>
    internal void UpdatePrintResources()
    {
        if (!IsFullyActive || BrowsingContext is null)
            return;

        CssImageFetching.FetchUsedImages(this, _fetchedCssImages ??= []);

        // https://html.spec.whatwg.org/multipage/iframe-embed-object.html#the-object-element: the object elements that only the
        // styles of the printing render load their resource (the tasks of the event loop run before the pages are painted)
        foreach (var node in Descendants())
        {
            if (node is HtmlObjectElement obj)
            {
                obj.UpdateIfRendered();
            }
        }
        if (_fonts is not null || ReadyState == DocumentReadyState.Complete)
        {
            Fonts.OnRenderingUpdate();
        }
    }

    /// <summary>Fetches the images used by the styles of the page contexts and of the page-margin boxes of the printing.</summary>
    internal void UpdatePrintPageResources(IEnumerable<ComputedStyle> styles)
    {
        if (!IsFullyActive || BrowsingContext is null)
            return;

        CssImageFetching.FetchImages(this, styles, _fetchedCssImages ??= []);
    }

    /// <summary>The environment of the screen, which the environment of the printing is derived from.</summary>
    internal MediaEnvironment GetScreenEnvironment() => StyleEngine.CreateEnvironment(this);
}
