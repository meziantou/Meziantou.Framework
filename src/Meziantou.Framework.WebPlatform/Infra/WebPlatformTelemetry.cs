using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Runtime.CompilerServices;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Infra;

/// <summary>
/// The activities and the metrics of the engine. Only the coarse steps of the pipeline are traced (the parsing of a document,
/// the rendering updates, the layouts, the paintings and the fetches): the work done per node, per box or per rule is not.
/// </summary>
/// <remarks>
/// The durations are measured with <see cref="Stopwatch"/>, never with the clock of an event loop: reading a virtual clock
/// (e.g. the one of the WPT runner) may advance it, which would change the behavior of the pages. Nothing is measured
/// while nobody listens.
/// </remarks>
internal static class WebPlatformTelemetry
{
    internal const string SourceName = "Meziantou.Framework.WebPlatform";
    internal const string MeterVersion = "1.0.0";

    internal const string ParseActivityName = "webplatform.parse";
    internal const string RenderingUpdateActivityName = "webplatform.rendering_update";
    internal const string LayoutActivityName = "webplatform.layout";
    internal const string PaintActivityName = "webplatform.paint";
    internal const string FetchActivityName = "webplatform.fetch";
    internal const string RasterActivityName = "webplatform.raster";
    internal const string ScriptActivityName = "webplatform.script";
    internal const string NavigationActivityName = "webplatform.navigation";
    internal const string DevToolsCommandActivityName = "webplatform.devtools.command";
    internal const string ImageDecodeActivityName = "webplatform.image.decode";
    internal const string InputEventActivityName = "webplatform.input_event";
    internal const string StyleSheetParseActivityName = "webplatform.stylesheet.parse";
    internal const string ImageEncodeActivityName = "webplatform.image.encode";
    internal const string LayoutBoxTreeActivityName = "webplatform.layout.box_tree";
    internal const string LayoutPassActivityName = "webplatform.layout.pass";
    internal const string FontLoadActivityName = "webplatform.font.load";
    internal const string FontDecodeActivityName = "webplatform.font.decode";
    internal const string ServiceWorkerFetchEventActivityName = "webplatform.service_worker.fetch_event";
    internal const string WorkerStartActivityName = "webplatform.worker.start";
    internal const string PrintActivityName = "webplatform.print";

    internal const string ParseDurationName = "meziantou.framework.web_platform.parse.duration";
    internal const string RenderingUpdateDurationName = "meziantou.framework.web_platform.rendering_update.duration";
    internal const string LayoutDurationName = "meziantou.framework.web_platform.layout.duration";
    internal const string PaintDurationName = "meziantou.framework.web_platform.paint.duration";
    internal const string FetchDurationName = "meziantou.framework.web_platform.fetch.duration";
    internal const string RasterDurationName = "meziantou.framework.web_platform.raster.duration";
    internal const string ScriptDurationName = "meziantou.framework.web_platform.script.duration";
    internal const string NavigationDurationName = "meziantou.framework.web_platform.navigation.duration";
    internal const string DevToolsCommandDurationName = "meziantou.framework.web_platform.devtools.command.duration";
    internal const string ImageDecodeDurationName = "meziantou.framework.web_platform.image.decode.duration";
    internal const string InputEventDurationName = "meziantou.framework.web_platform.input_event.duration";
    internal const string StyleSheetParseDurationName = "meziantou.framework.web_platform.stylesheet.parse.duration";
    internal const string ImageEncodeDurationName = "meziantou.framework.web_platform.image.encode.duration";
    internal const string LayoutBoxTreeDurationName = "meziantou.framework.web_platform.layout.box_tree.duration";
    internal const string FontLoadDurationName = "meziantou.framework.web_platform.font.load.duration";
    internal const string FontDecodeDurationName = "meziantou.framework.web_platform.font.decode.duration";
    internal const string ServiceWorkerFetchEventDurationName = "meziantou.framework.web_platform.service_worker.fetch_event.duration";
    internal const string WorkerStartDurationName = "meziantou.framework.web_platform.worker.start.duration";
    internal const string PrintDurationName = "meziantou.framework.web_platform.print.duration";
    internal const string TaskDurationName = "meziantou.framework.web_platform.event_loop.task.duration";
    internal const string QueuedTasksName = "meziantou.framework.web_platform.event_loop.queued_tasks";

    internal const string DocumentTypeTagName = "webplatform.document.type";
    internal const string InputLengthTagName = "webplatform.parse.input_length";
    internal const string InRenderingUpdateTagName = "webplatform.layout.in_rendering_update";
    internal const string BoxTreeTagName = "webplatform.layout.box_tree";
    internal const string LayoutPassesTagName = "webplatform.layout.passes";
    internal const string LayoutCacheHitsTagName = "webplatform.layout.cache_hits";
    internal const string PaintKindTagName = "webplatform.paint.kind";
    internal const string DisplayListItemsTagName = "webplatform.paint.display_list_items";
    internal const string FetchDestinationTagName = "webplatform.fetch.destination";
    internal const string FetchCacheStateTagName = "webplatform.fetch.cache_state";
    internal const string HttpMethodTagName = "http.request.method";
    internal const string HttpStatusCodeTagName = "http.response.status_code";
    internal const string UrlSchemeTagName = "url.scheme";
    internal const string UrlFullTagName = "url.full";
    internal const string RasterTargetTagName = "webplatform.raster.target";
    internal const string RasterPixelsTagName = "webplatform.raster.pixels";
    internal const string RasterDisplayListItemsTagName = "webplatform.raster.display_list_items";
    internal const string TaskKindTagName = "webplatform.task.kind";
    internal const string ScriptTypeTagName = "webplatform.script.type";
    internal const string NavigationTypeTagName = "webplatform.navigation.type";
    internal const string DevToolsMethodTagName = "webplatform.devtools.method";
    internal const string ImageFormatTagName = "webplatform.image.format";
    internal const string EventTypeTagName = "webplatform.event.type";
    internal const string StyleSheetRulesTagName = "webplatform.stylesheet.rules";
    internal const string StyleSheetInputLengthTagName = "webplatform.stylesheet.input_length";
    internal const string EventCanceledTagName = "webplatform.event.canceled";
    internal const string ImagePixelsTagName = "webplatform.image.pixels";
    internal const string ImagePurposeTagName = "webplatform.image.purpose";
    internal const string DevToolsSessionTagName = "webplatform.devtools.target_session";
    internal const string NavigationTopLevelTagName = "webplatform.navigation.top_level";
    internal const string NavigationOutcomeTagName = "webplatform.navigation.outcome";
    internal const string FontFamilyTagName = "webplatform.font.family";
    internal const string FontFormatTagName = "webplatform.font.format";
    internal const string FontInputLengthTagName = "webplatform.font.input_length";
    internal const string ServiceWorkerFetchEventOutcomeTagName = "webplatform.service_worker.fetch_event.outcome";
    internal const string WorkerKindTagName = "webplatform.worker.kind";
    internal const string WorkerOutcomeTagName = "webplatform.worker.outcome";
    internal const string PrintPagesTagName = "webplatform.print.pages";
    internal const string ErrorTypeTagName = "error.type";

    internal const string HtmlDocumentType = "html";
    internal const string XmlDocumentType = "xml";

    internal const string BoxTreeBuilt = "build";
    internal const string BoxTreePatched = "patch";
    internal const string BoxTreeReused = "reuse";

    internal const string PaintKindViewport = "viewport";
    internal const string PaintKindFullPage = "full_page";
    internal const string PaintKindCapture = "capture";

    internal const string RasterTargetScreenshot = "screenshot";
    internal const string RasterTargetSurface = "surface";

    internal const string ScriptTypeClassic = "classic";
    internal const string ScriptTypeModule = "module";

    /// <summary>The method of a DevTools command that does not exist, in the metrics (the clients choose the names).</summary>
    internal const string DevToolsOtherMethod = "_OTHER";

    internal const string ImagePurposeScreenshot = "screenshot";
    internal const string ImagePurposeCanvas = "canvas";
    internal const string InvalidImageErrorType = "invalid_image";

    internal const string NavigationTypePush = "push";
    internal const string NavigationTypeReplace = "replace";
    internal const string NavigationTypeTraverse = "traverse";

    internal const string NavigationOutcomeCompleted = "completed";
    internal const string NavigationOutcomeAborted = "aborted";
    internal const string NavigationOutcomeNoDocument = "no_document";

    internal const string NavigationResponseEventName = "webplatform.navigation.response";
    internal const string NavigationDomContentLoadedEventName = "webplatform.navigation.dom_content_loaded";

    internal const string TaskKindTask = "task";
    internal const string TaskKindScheduler = "scheduler";
    internal const string TaskKindIdle = "idle";

    internal const string InvalidFontErrorType = "invalid_font";

    internal const string ServiceWorkerFetchEventResponded = "responded";
    internal const string ServiceWorkerFetchEventFallback = "fallback";
    internal const string ServiceWorkerFetchEventNetworkError = "network_error";

    internal const string WorkerKindDedicated = "dedicated";
    internal const string WorkerKindShared = "shared";
    internal const string WorkerKindService = "service";

    internal const string WorkerOutcomeStarted = "started";
    internal const string WorkerOutcomeAbrupt = "abrupt";
    internal const string WorkerOutcomeFailed = "failed";
    internal const string WorkerOutcomeTerminated = "terminated";

    internal const string NetworkErrorType = "network_error";
    internal const string AbortedErrorType = "aborted";

    public static readonly ActivitySource ActivitySource = new(SourceName, MeterVersion);

    private static readonly Meter Meter = new(SourceName, MeterVersion);

    private static readonly Histogram<double> ParseDuration = Meter.CreateHistogram<double>(ParseDurationName, unit: "s", description: "Duration of the parsing of the documents, until the parser finishes or waits for a script.");
    private static readonly Histogram<double> RenderingUpdateDuration = Meter.CreateHistogram<double>(RenderingUpdateDurationName, unit: "s", description: "Duration of the rendering updates of the event loops (the animation frame callbacks, the styles, the layout, the observers).");
    private static readonly Histogram<double> LayoutDuration = Meter.CreateHistogram<double>(LayoutDurationName, unit: "s", description: "Duration of the layouts of the documents (the box tree, and the layout passes).");
    private static readonly Histogram<double> PaintDuration = Meter.CreateHistogram<double>(PaintDurationName, unit: "s", description: "Duration of the paintings of the documents into display lists.");
    private static readonly Histogram<double> FetchDuration = Meter.CreateHistogram<double>(FetchDurationName, unit: "s", description: "Duration of the fetches, until their response is available.");
    private static readonly Histogram<double> RasterDuration = Meter.CreateHistogram<double>(RasterDurationName, unit: "s", description: "Duration of the rasterization of the display lists into pixels.");
    private static readonly Histogram<double> ScriptDuration = Meter.CreateHistogram<double>(ScriptDurationName, unit: "s", description: "Duration of the classic and module scripts, including the microtask checkpoint that follows them.");
    private static readonly Histogram<double> NavigationDuration = Meter.CreateHistogram<double>(NavigationDurationName, unit: "s", description: "Duration of the navigations, from their start to the end of the load event of their document.");
    private static readonly Histogram<double> DevToolsCommandDuration = Meter.CreateHistogram<double>(DevToolsCommandDurationName, unit: "s", description: "Duration of the commands of the DevTools protocol, from their reception to their response.");
    private static readonly Histogram<double> ImageDecodeDuration = Meter.CreateHistogram<double>(ImageDecodeDurationName, unit: "s", description: "Duration of the decoding of the frames of the images.");
    private static readonly Histogram<double> ImageEncodeDuration = Meter.CreateHistogram<double>(ImageEncodeDurationName, unit: "s", description: "Duration of the encoding of the screenshots and of the canvases into image files.");
    private static readonly Histogram<double> InputEventDuration = Meter.CreateHistogram<double>(InputEventDurationName, unit: "s", description: "Duration of the dispatch of the trusted events of the user interactions, with their default actions.");
    private static readonly Histogram<double> StyleSheetParseDuration = Meter.CreateHistogram<double>(StyleSheetParseDurationName, unit: "s", description: "Duration of the parsing of the style sheets.");
    private static readonly Histogram<double> LayoutBoxTreeDuration = Meter.CreateHistogram<double>(LayoutBoxTreeDurationName, unit: "s", description: "Duration of the building or the patching of the box trees of the layouts (the computed styles of the elements, and their boxes).");
    private static readonly Histogram<double> FontLoadDuration = Meter.CreateHistogram<double>(FontLoadDurationName, unit: "s", description: "Duration of the loading of the web fonts, from the start of their load to the first source that is a font.");
    private static readonly Histogram<double> FontDecodeDuration = Meter.CreateHistogram<double>(FontDecodeDurationName, unit: "s", description: "Duration of the decoding and the validation of the font files.");
    private static readonly Histogram<double> ServiceWorkerFetchEventDuration = Meter.CreateHistogram<double>(ServiceWorkerFetchEventDurationName, unit: "s", description: "Duration of the fetch events of the service workers, from the start of the worker to the response of the event.");
    private static readonly Histogram<double> WorkerStartDuration = Meter.CreateHistogram<double>(WorkerStartDurationName, unit: "s", description: "Duration of the start of the workers, from their creation to the end of the first run of their script.");
    private static readonly Histogram<double> PrintDuration = Meter.CreateHistogram<double>(PrintDurationName, unit: "s", description: "Duration of the printing of the documents into PDF documents.");
    private static readonly Histogram<double> TaskDuration = Meter.CreateHistogram<double>(TaskDurationName, unit: "s", description: "Duration of the tasks of the event loops, including their microtask checkpoint.");

    /// <summary>The event loops whose queued tasks <see cref="QueuedTasksName"/> reports (the keys only: the values are not used).</summary>
    private static readonly ConditionalWeakTable<DomEventLoop, object?> EventLoops = CreateEventLoops();

    private static ConditionalWeakTable<DomEventLoop, object?> CreateEventLoops()
    {
        // The meter keeps the gauge, which is observed only once the table is assigned
        Meter.CreateObservableGauge(QueuedTasksName, GetQueuedTaskCount, unit: "{task}", description: "Number of tasks queued in the event loops that are not disposed.");
        return new ConditionalWeakTable<DomEventLoop, object?>();
    }

    /// <summary>
    /// A measure in progress: its activity, its start (0 when neither the histogram nor <paramref name="metrics"/> need the
    /// duration), and the metrics of the event loop to update.
    /// </summary>
    internal readonly struct Measure(Activity? activity, long startTimestamp, EventLoopMetrics? metrics = null)
    {
        public Activity? Activity { get; } = activity;

        public long StartTimestamp { get; } = startTimestamp;

        public EventLoopMetrics? Metrics { get; } = metrics;

        /// <summary>Gets whether the measure is in progress: it has an activity or a start.</summary>
        public bool IsActive => Activity is not null || StartTimestamp != 0;

        public TimeSpan GetElapsedTime() => Stopwatch.GetElapsedTime(StartTimestamp);
    }

    /// <summary>Makes an activity the current activity until the scope is disposed (nothing when <paramref name="activity"/> is null).</summary>
    public static ActivityScope EnterActivity(Activity? activity) => new(activity);

    internal readonly struct ActivityScope : IDisposable
    {
        private readonly Activity? _previous;
        private readonly bool _entered;

        public ActivityScope(Activity? activity)
        {
            if (activity is null)
                return;

            _previous = Activity.Current;
            _entered = true;
            Activity.Current = activity;
        }

        public void Dispose()
        {
            if (_entered)
            {
                Activity.Current = _previous;
            }
        }
    }

    /// <summary>Sets the <c>url.scheme</c> and <c>url.full</c> tags (the full URL for the http, https and file URLs only).</summary>
    private static void SetUrlTags(Activity activity, Urls.UrlRecord url)
    {
        activity.SetTag(UrlSchemeTagName, url.Scheme);

        // The data: URLs contain their body, and the blob: URLs are not meaningful outside of the page
        if (url.Scheme is "http" or "https" or "file")
        {
            activity.SetTag(UrlFullTagName, GetRedactedUrl(url));
        }
    }

    /// <summary>
    /// Serializes a URL for the <c>url.full</c> tag, without its fragment: as the OpenTelemetry semantic conventions require, the
    /// credentials are replaced by <c>REDACTED</c>, and, as in System.Net.Http, the query is replaced by <c>*</c> (it often
    /// contains tokens or signatures).
    /// </summary>
    internal static string GetRedactedUrl(Urls.UrlRecord url)
    {
        if (url.IncludesCredentials || url.Query is { Length: > 0 })
        {
            url = url.Clone();
            if (url.IncludesCredentials)
            {
                url.Username = "REDACTED";
                url.Password = "REDACTED";
            }

            if (url.Query is { Length: > 0 })
            {
                url.Query = "*";
            }
        }

        return url.Serialize(excludeFragment: true);
    }

    private static Measure Start(string activityName, Histogram<double> histogram, EventLoopMetrics? metrics = null)
    {
        var activity = ActivitySource.HasListeners() ? ActivitySource.StartActivity(activityName) : null;
        return new Measure(activity, histogram.Enabled || metrics is not null ? Stopwatch.GetTimestamp() : 0, metrics);
    }

    private static void SetError(Activity? activity, string errorType, string? description)
    {
        if (activity is null)
            return;

        activity.SetTag(ErrorTypeTagName, errorType);
        activity.SetStatus(ActivityStatusCode.Error, description);
    }

    public static Measure StartParse(string documentType, int inputLength)
    {
        var measure = Start(ParseActivityName, ParseDuration);
        if (measure.Activity is { IsAllDataRequested: true } activity)
        {
            activity.SetTag(DocumentTypeTagName, documentType);
            activity.SetTag(InputLengthTagName, inputLength);
        }

        return measure;
    }

    public static void StopParse(in Measure measure, string documentType, Exception? exception)
    {
        if (exception is not null)
        {
            SetError(measure.Activity, exception.GetType().FullName!, exception.Message);
        }

        measure.Activity?.Dispose();
        if (measure.StartTimestamp != 0)
        {
            ParseDuration.Record(measure.GetElapsedTime().TotalSeconds, new KeyValuePair<string, object?>(DocumentTypeTagName, documentType), new KeyValuePair<string, object?>(ErrorTypeTagName, exception?.GetType().FullName));
        }
    }

    public static Measure StartRenderingUpdate() => Start(RenderingUpdateActivityName, RenderingUpdateDuration);

    public static void StopRenderingUpdate(in Measure measure)
    {
        measure.Activity?.Dispose();
        if (measure.StartTimestamp != 0)
        {
            RenderingUpdateDuration.Record(measure.GetElapsedTime().TotalSeconds);
        }
    }

    public static Measure StartLayout(bool inRenderingUpdate, EventLoopMetrics? metrics)
    {
        var measure = Start(LayoutActivityName, LayoutDuration, metrics);
        measure.Activity?.SetTag(InRenderingUpdateTagName, inRenderingUpdate);
        return measure;
    }

    public static void StopLayout(in Measure measure, bool inRenderingUpdate, string boxTree, int passes, int cacheHits)
    {
        if (measure.Activity is { } activity)
        {
            if (activity.IsAllDataRequested)
            {
                activity.SetTag(BoxTreeTagName, boxTree);
                activity.SetTag(LayoutPassesTagName, passes);
                activity.SetTag(LayoutCacheHitsTagName, cacheHits);
            }

            activity.Dispose();
        }

        if (measure.StartTimestamp != 0)
        {
            var elapsed = measure.GetElapsedTime();
            measure.Metrics?.AddLayout(elapsed);
            if (LayoutDuration.Enabled)
            {
                LayoutDuration.Record(elapsed.TotalSeconds, new KeyValuePair<string, object?>(InRenderingUpdateTagName, inRenderingUpdate), new KeyValuePair<string, object?>(BoxTreeTagName, boxTree));
            }
        }
    }

    public static Measure StartPaint(string kind)
    {
        var measure = Start(PaintActivityName, PaintDuration);
        measure.Activity?.SetTag(PaintKindTagName, kind);
        return measure;
    }

    public static void StopPaint(in Measure measure, string kind, int displayListItems)
    {
        if (measure.Activity is { } activity)
        {
            if (activity.IsAllDataRequested)
            {
                activity.SetTag(DisplayListItemsTagName, displayListItems);
            }

            activity.Dispose();
        }

        if (measure.StartTimestamp != 0)
        {
            PaintDuration.Record(measure.GetElapsedTime().TotalSeconds, new KeyValuePair<string, object?>(PaintKindTagName, kind));
        }
    }

    public static Measure StartRaster(string target, int width, int height, int displayListItems)
    {
        var measure = Start(RasterActivityName, RasterDuration);
        if (measure.Activity is { IsAllDataRequested: true } activity)
        {
            activity.SetTag(RasterTargetTagName, target);
            activity.SetTag(RasterPixelsTagName, (long)width * height);
            activity.SetTag(RasterDisplayListItemsTagName, displayListItems);
        }

        return measure;
    }

    public static void StopRaster(in Measure measure, string target, Exception? exception)
    {
        if (exception is not null)
        {
            SetError(measure.Activity, exception.GetType().FullName!, exception.Message);
        }

        measure.Activity?.Dispose();
        if (measure.StartTimestamp != 0)
        {
            RasterDuration.Record(measure.GetElapsedTime().TotalSeconds, new KeyValuePair<string, object?>(RasterTargetTagName, target), new KeyValuePair<string, object?>(ErrorTypeTagName, exception?.GetType().FullName));
        }
    }

    /// <summary>
    /// Starts the measure of a navigation, which ends with the load event of its document (see <see cref="StopNavigation"/>).
    /// Its activity is not the current activity: the steps of the navigation enter it (see <see cref="EnterActivity"/>).
    /// </summary>
    public static Measure StartNavigation(Urls.UrlRecord url, string type, bool topLevel)
    {
        var previous = Activity.Current;
        var measure = Start(NavigationActivityName, NavigationDuration);
        if (measure.Activity is { } activity)
        {
            if (activity.IsAllDataRequested)
            {
                SetUrlTags(activity, url);
                activity.SetTag(NavigationTypeTagName, type);
                activity.SetTag(NavigationTopLevelTagName, topLevel);
            }

            Activity.Current = previous;
        }

        return measure;
    }

    public static void AddEvent(in Measure measure, string name)
    {
        if (measure.Activity is { IsAllDataRequested: true } activity)
        {
            activity.AddEvent(new ActivityEvent(name));
        }
    }

    public static void StopNavigation(in Measure measure, bool topLevel, string outcome)
    {
        if (measure.Activity is { } activity)
        {
            activity.SetTag(NavigationOutcomeTagName, outcome);
            StopDetached(activity);
        }

        if (measure.StartTimestamp != 0)
        {
            NavigationDuration.Record(measure.GetElapsedTime().TotalSeconds, new KeyValuePair<string, object?>(NavigationTopLevelTagName, topLevel), new KeyValuePair<string, object?>(NavigationOutcomeTagName, outcome));
        }
    }

    /// <summary>
    /// Stops an activity that is not the current activity, without changing the current activity (<see cref="Activity.Stop"/>
    /// sets the parent of the activity as the current activity). When it is stopped in its own scope (see <see cref="EnterActivity"/>),
    /// what runs afterwards in the scope has no current activity, until the scope ends.
    /// </summary>
    private static void StopDetached(Activity activity)
    {
        var current = Activity.Current;
        activity.Dispose();
        Activity.Current = current == activity ? null : current;
    }

    /// <summary>
    /// Starts the measure of a command of the DevTools protocol, which ends with its response (see <see cref="StopDevToolsCommand"/>).
    /// Its activity is not the current activity: the steps of the command enter it (see <see cref="EnterActivity"/>).
    /// </summary>
    public static Measure StartDevToolsCommand(string method, bool isSessionCommand)
    {
        var previous = Activity.Current;
        var measure = Start(DevToolsCommandActivityName, DevToolsCommandDuration);
        if (measure.Activity is { } activity)
        {
            if (activity.IsAllDataRequested)
            {
                activity.DisplayName = method;
                activity.SetTag(DevToolsMethodTagName, method);
                activity.SetTag(DevToolsSessionTagName, isSessionCommand);
            }

            Activity.Current = previous;
        }

        return measure;
    }

    /// <param name="measure">The measure started by <see cref="StartDevToolsCommand"/>.</param>
    /// <param name="method">The method of the command.</param>
    /// <param name="methodExists">Whether the method exists: the metrics record the other methods as <see cref="DevToolsOtherMethod"/>.</param>
    /// <param name="exception">The exception of the command, or null when it succeeded.</param>
    public static void StopDevToolsCommand(in Measure measure, string method, bool methodExists, Exception? exception)
    {
        if (measure.Activity is { } activity)
        {
            if (exception is not null)
            {
                SetError(activity, exception.GetType().FullName!, exception.Message);
            }

            StopDetached(activity);
        }

        if (measure.StartTimestamp != 0)
        {
            DevToolsCommandDuration.Record(measure.GetElapsedTime().TotalSeconds, new KeyValuePair<string, object?>(DevToolsMethodTagName, methodExists ? method : DevToolsOtherMethod), new KeyValuePair<string, object?>(ErrorTypeTagName, exception?.GetType().FullName));
        }
    }

    public static Measure StartImageDecode(string format, int width, int height)
    {
        var measure = Start(ImageDecodeActivityName, ImageDecodeDuration);
        if (measure.Activity is { IsAllDataRequested: true } activity)
        {
            activity.SetTag(ImageFormatTagName, format);
            activity.SetTag(ImagePixelsTagName, (long)width * height);
        }

        return measure;
    }

    /// <param name="measure">The measure started by <see cref="StartImageDecode"/>.</param>
    /// <param name="format">The MIME type of the format of the image.</param>
    /// <param name="decoded">Whether the frame was decoded (else the image is not valid).</param>
    /// <param name="exception">The exception of the decoder, or null.</param>
    public static void StopImageDecode(in Measure measure, string format, bool decoded, Exception? exception)
    {
        var errorType = exception?.GetType().FullName ?? (decoded ? null : InvalidImageErrorType);
        if (errorType is not null)
        {
            SetError(measure.Activity, errorType, exception?.Message);
        }

        measure.Activity?.Dispose();
        if (measure.StartTimestamp != 0)
        {
            ImageDecodeDuration.Record(measure.GetElapsedTime().TotalSeconds, new KeyValuePair<string, object?>(ImageFormatTagName, format), new KeyValuePair<string, object?>(ErrorTypeTagName, errorType));
        }
    }

    public static Measure StartImageEncode(string purpose, int width, int height)
    {
        var measure = Start(ImageEncodeActivityName, ImageEncodeDuration);
        if (measure.Activity is { IsAllDataRequested: true } activity)
        {
            activity.SetTag(ImagePurposeTagName, purpose);
            activity.SetTag(ImagePixelsTagName, (long)width * height);
        }

        return measure;
    }

    /// <param name="measure">The measure started by <see cref="StartImageEncode"/>.</param>
    /// <param name="purpose">What the image is (see <see cref="ImagePurposeScreenshot"/>).</param>
    /// <param name="format">The MIME type of the file, or null when the encoding failed.</param>
    /// <param name="exception">The exception of the encoder, or null.</param>
    public static void StopImageEncode(in Measure measure, string purpose, string? format, Exception? exception)
    {
        if (measure.Activity is { } activity)
        {
            if (format is not null && activity.IsAllDataRequested)
            {
                activity.SetTag(ImageFormatTagName, format);
            }

            if (exception is not null)
            {
                SetError(activity, exception.GetType().FullName!, exception.Message);
            }

            activity.Dispose();
        }

        if (measure.StartTimestamp != 0)
        {
            ImageEncodeDuration.Record(measure.GetElapsedTime().TotalSeconds, new KeyValuePair<string, object?>(ImagePurposeTagName, purpose), new KeyValuePair<string, object?>(ImageFormatTagName, format), new KeyValuePair<string, object?>(ErrorTypeTagName, exception?.GetType().FullName));
        }
    }

    /// <summary>Gets whether the input events are traced or measured (see <see cref="StartInputEvent"/>).</summary>
    public static bool IsInputEventEnabled => ActivitySource.HasListeners() || InputEventDuration.Enabled;

    public static Measure StartInputEvent(string type)
    {
        var measure = Start(InputEventActivityName, InputEventDuration);
        if (measure.Activity is { IsAllDataRequested: true } activity)
        {
            activity.DisplayName = InputEventActivityName + " " + type;
            activity.SetTag(EventTypeTagName, type);
        }

        return measure;
    }

    public static void StopInputEvent(in Measure measure, string type, bool canceled, Exception? exception)
    {
        if (measure.Activity is { } activity)
        {
            if (activity.IsAllDataRequested)
            {
                activity.SetTag(EventCanceledTagName, canceled);
            }

            if (exception is not null)
            {
                SetError(activity, exception.GetType().FullName!, exception.Message);
            }

            activity.Dispose();
        }

        if (measure.StartTimestamp != 0)
        {
            InputEventDuration.Record(measure.GetElapsedTime().TotalSeconds, new KeyValuePair<string, object?>(EventTypeTagName, type), new KeyValuePair<string, object?>(ErrorTypeTagName, exception?.GetType().FullName));
        }
    }

    public static Measure StartStyleSheetParse(int inputLength)
    {
        var measure = Start(StyleSheetParseActivityName, StyleSheetParseDuration);
        if (measure.Activity is { IsAllDataRequested: true } activity)
        {
            activity.SetTag(StyleSheetInputLengthTagName, inputLength);
        }

        return measure;
    }

    public static void StopStyleSheetParse(in Measure measure, int rules, Exception? exception)
    {
        if (measure.Activity is { } activity)
        {
            if (activity.IsAllDataRequested)
            {
                activity.SetTag(StyleSheetRulesTagName, rules);
            }

            if (exception is not null)
            {
                SetError(activity, exception.GetType().FullName!, exception.Message);
            }

            activity.Dispose();
        }

        if (measure.StartTimestamp != 0)
        {
            StyleSheetParseDuration.Record(measure.GetElapsedTime().TotalSeconds, new KeyValuePair<string, object?>(ErrorTypeTagName, exception?.GetType().FullName));
        }
    }

    /// <summary>Returns the start of a task for <see cref="StopTask"/>, or 0 when its duration is not needed.</summary>
    public static long StartTask(EventLoopMetrics? metrics) => TaskDuration.Enabled || metrics is not null ? Stopwatch.GetTimestamp() : 0;

    public static void StopTask(long startTimestamp, string kind, EventLoopMetrics? metrics)
    {
        if (startTimestamp != 0)
        {
            var elapsed = Stopwatch.GetElapsedTime(startTimestamp);
            metrics?.AddTask(elapsed);
            if (TaskDuration.Enabled)
            {
                TaskDuration.Record(elapsed.TotalSeconds, new KeyValuePair<string, object?>(TaskKindTagName, kind));
            }
        }
    }

    /// <summary>
    /// Starts the measure of a script. A script that runs while a script runs (<paramref name="nested"/>, e.g. a script inserted
    /// by <c>document.write</c>) has an activity, but its duration is part of the duration of the outer script.
    /// </summary>
    public static Measure StartScript(string type, string url, bool nested, EventLoopMetrics? metrics)
    {
        var activity = ActivitySource.HasListeners() ? ActivitySource.StartActivity(ScriptActivityName) : null;
        if (activity is { IsAllDataRequested: true })
        {
            activity.SetTag(ScriptTypeTagName, type);

            // The data: URLs contain their body, and the blob: URLs are not meaningful outside of the page
            if (Urls.UrlParser.Parse(url, baseUrl: null) is { Scheme: "http" or "https" or "file" } parsedUrl)
            {
                activity.SetTag(UrlFullTagName, GetRedactedUrl(parsedUrl));
            }
        }

        if (nested)
            return new Measure(activity, startTimestamp: 0);

        return new Measure(activity, ScriptDuration.Enabled || metrics is not null ? Stopwatch.GetTimestamp() : 0, metrics);
    }

    public static void StopScript(in Measure measure, string type, Exception? exception)
    {
        if (exception is not null)
        {
            SetError(measure.Activity, exception.GetType().FullName!, exception.Message);
        }

        measure.Activity?.Dispose();
        if (measure.StartTimestamp != 0)
        {
            var elapsed = measure.GetElapsedTime();
            measure.Metrics?.AddScript(elapsed);
            if (ScriptDuration.Enabled)
            {
                ScriptDuration.Record(elapsed.TotalSeconds, new KeyValuePair<string, object?>(ScriptTypeTagName, type), new KeyValuePair<string, object?>(ErrorTypeTagName, exception?.GetType().FullName));
            }
        }
    }

    /// <summary>Reports the queued tasks of an event loop in <see cref="QueuedTasksName"/>.</summary>
    public static void RegisterEventLoop(DomEventLoop eventLoop) => EventLoops.TryAdd(eventLoop, value: null);

    private static long GetQueuedTaskCount()
    {
        var count = 0L;
        foreach (var (eventLoop, _) in EventLoops)
        {
            count += eventLoop.QueuedTaskCount;
        }

        return count;
    }

    /// <summary>
    /// Traces a fetch until its response is available. The activity is the parent of the activities of the fetch (it is the
    /// current activity of <paramref name="fetch"/>), but not of the code that runs after the fetch is started.
    /// </summary>
    public static Task<FetchResponse> TraceFetch(FetchRequest request, Func<FetchRequest, CancellationToken, Task<FetchResponse>> fetch, CancellationToken cancellationToken)
    {
        if (!ActivitySource.HasListeners() && !FetchDuration.Enabled)
            return fetch(request, cancellationToken);

        var previous = Activity.Current;
        var measure = Start(FetchActivityName, FetchDuration);
        if (measure.Activity is { IsAllDataRequested: true } activity)
        {
            activity.SetTag(HttpMethodTagName, request.Method);
            SetUrlTags(activity, request.CurrentUrl);
            activity.SetTag(FetchDestinationTagName, FetchMetadata.GetDestinationName(request.Destination));
        }

        Task<FetchResponse> task;
        try
        {
            task = fetch(request, cancellationToken);
        }
        catch (Exception ex)
        {
            StopFetch(measure, request, response: null, ex);
            throw;
        }
        finally
        {
            // The code that runs after the fetch is started is not part of the fetch
            Activity.Current = previous;
        }

        return WhenFetchCompleted(task, measure, request);
    }

    private static async Task<FetchResponse> WhenFetchCompleted(Task<FetchResponse> task, Measure measure, FetchRequest request)
    {
        try
        {
            var response = await task.ConfigureAwait(false);
            StopFetch(measure, request, response, exception: null);
            return response;
        }
        catch (Exception ex)
        {
            StopFetch(measure, request, response: null, ex);
            throw;
        }
    }

    private static void StopFetch(in Measure measure, FetchRequest request, FetchResponse? response, Exception? exception)
    {
        var errorType = exception is not null ? exception.GetType().FullName
            : response is null ? null
            : response.Aborted ? AbortedErrorType
            : response.IsNetworkError ? NetworkErrorType
            : null;
        var cacheState = response?.Internal.CacheState is { Length: > 0 } state ? state : null;
        if (measure.Activity is { } activity)
        {
            if (activity.IsAllDataRequested)
            {
                if (response is { IsNetworkError: false })
                {
                    activity.SetTag(HttpStatusCodeTagName, response.Internal.Status);
                }

                if (cacheState is not null)
                {
                    activity.SetTag(FetchCacheStateTagName, cacheState);
                }
            }

            if (errorType is not null)
            {
                SetError(activity, errorType, exception?.Message);
            }

            activity.Dispose();
        }

        if (measure.StartTimestamp != 0)
        {
            FetchDuration.Record(
                measure.GetElapsedTime().TotalSeconds,
                new KeyValuePair<string, object?>(FetchDestinationTagName, FetchMetadata.GetDestinationName(request.Destination)),
                new KeyValuePair<string, object?>(FetchCacheStateTagName, cacheState),
                new KeyValuePair<string, object?>(ErrorTypeTagName, errorType));
        }
    }

    /// <summary>
    /// Starts the measure of the box tree of a layout when it is built or patched, a child of the layout activity: the elements
    /// whose styles changed get their computed style and their boxes again.
    /// </summary>
    public static Measure StartLayoutBoxTree() => Start(LayoutBoxTreeActivityName, LayoutBoxTreeDuration);

    /// <summary>Stops the measure of <see cref="StartLayoutBoxTree"/>, and resets it so that it is stopped once.</summary>
    public static void StopLayoutBoxTree(ref Measure measure, string boxTree)
    {
        if (!measure.IsActive)
            return;

        if (measure.Activity is { } activity)
        {
            if (activity.IsAllDataRequested)
            {
                activity.SetTag(BoxTreeTagName, boxTree);
            }

            activity.Dispose();
        }

        if (measure.StartTimestamp != 0)
        {
            LayoutBoxTreeDuration.Record(measure.GetElapsedTime().TotalSeconds, new KeyValuePair<string, object?>(BoxTreeTagName, boxTree));
        }

        measure = default;
    }

    /// <summary>Starts the activity of a layout pass, a child of the layout activity (the duration of the passes is part of the duration of the layout).</summary>
    public static Activity? StartLayoutPass() => ActivitySource.HasListeners() ? ActivitySource.StartActivity(LayoutPassActivityName) : null;

    /// <summary>Stops the activity of <see cref="StartLayoutPass"/>, and resets it so that it is stopped once.</summary>
    public static void StopLayoutPass(ref Activity? activity, int cacheHits)
    {
        if (activity is null)
            return;

        if (activity.IsAllDataRequested)
        {
            activity.SetTag(LayoutCacheHitsTagName, cacheHits);
        }

        activity.Dispose();
        activity = null;
    }

    /// <summary>
    /// Starts the measure of the load of a web font, which ends when a source is a font or when no source is (see
    /// <see cref="StopFontLoad"/>). Its activity is not the current activity: the steps of the load enter it (see <see cref="EnterActivity"/>).
    /// </summary>
    public static Measure StartFontLoad(string family)
    {
        var previous = Activity.Current;
        var measure = Start(FontLoadActivityName, FontLoadDuration);
        if (measure.Activity is { } activity)
        {
            if (activity.IsAllDataRequested)
            {
                activity.SetTag(FontFamilyTagName, family);
            }

            Activity.Current = previous;
        }

        return measure;
    }

    /// <param name="measure">The measure started by <see cref="StartFontLoad"/>.</param>
    /// <param name="format">The format of the font file that was loaded, or null when the font face cannot be loaded.</param>
    /// <param name="errorType">The name of the exception of the load (e.g. <c>NetworkError</c>), or null.</param>
    public static void StopFontLoad(in Measure measure, string? format, string? errorType)
    {
        if (measure.Activity is { } activity)
        {
            if (format is not null && activity.IsAllDataRequested)
            {
                activity.SetTag(FontFormatTagName, format);
            }

            if (errorType is not null)
            {
                SetError(activity, errorType, description: null);
            }

            StopDetached(activity);
        }

        if (measure.StartTimestamp != 0)
        {
            FontLoadDuration.Record(measure.GetElapsedTime().TotalSeconds, new KeyValuePair<string, object?>(ErrorTypeTagName, errorType));
        }
    }

    public static Measure StartFontDecode(int inputLength)
    {
        var measure = Start(FontDecodeActivityName, FontDecodeDuration);
        if (measure.Activity is { IsAllDataRequested: true } activity)
        {
            activity.SetTag(FontInputLengthTagName, inputLength);
        }

        return measure;
    }

    /// <param name="measure">The measure started by <see cref="StartFontDecode"/>.</param>
    /// <param name="format">The format of the font file (see <see cref="GetFontFormatName"/>), or null when the data is not a font file.</param>
    /// <param name="exception">The exception of the decoder, or null.</param>
    public static void StopFontDecode(in Measure measure, string? format, Exception? exception)
    {
        var errorType = exception?.GetType().FullName ?? (format is null ? InvalidFontErrorType : null);
        if (measure.Activity is { } activity)
        {
            if (format is not null && activity.IsAllDataRequested)
            {
                activity.SetTag(FontFormatTagName, format);
            }

            if (errorType is not null)
            {
                SetError(activity, errorType, exception?.Message);
            }

            activity.Dispose();
        }

        if (measure.StartTimestamp != 0)
        {
            FontDecodeDuration.Record(measure.GetElapsedTime().TotalSeconds, new KeyValuePair<string, object?>(FontFormatTagName, format), new KeyValuePair<string, object?>(ErrorTypeTagName, errorType));
        }
    }

    public static string GetFontFormatName(Css.Fonts.FontFileFormat format) => format switch
    {
        Css.Fonts.FontFileFormat.Woff => "woff",
        Css.Fonts.FontFileFormat.Woff2 => "woff2",
        Css.Fonts.FontFileFormat.Collection => "collection",
        _ => "opentype",
    };

    public static Measure StartServiceWorkerFetchEvent(FetchRequest request)
    {
        var measure = Start(ServiceWorkerFetchEventActivityName, ServiceWorkerFetchEventDuration);
        if (measure.Activity is { IsAllDataRequested: true } activity)
        {
            SetUrlTags(activity, request.CurrentUrl);
            activity.SetTag(FetchDestinationTagName, FetchMetadata.GetDestinationName(request.Destination));
        }

        return measure;
    }

    /// <param name="measure">The measure started by <see cref="StartServiceWorkerFetchEvent"/>.</param>
    /// <param name="response">The response of the fetch event, null when the request goes to the network.</param>
    /// <param name="exception">The exception of the dispatch, or null.</param>
    public static void StopServiceWorkerFetchEvent(in Measure measure, FetchResponse? response, Exception? exception)
    {
        var outcome = exception is not null ? null
            : response is null ? ServiceWorkerFetchEventFallback
            : response.IsNetworkError ? ServiceWorkerFetchEventNetworkError
            : ServiceWorkerFetchEventResponded;
        var errorType = exception?.GetType().FullName ?? (response is { IsNetworkError: true } ? NetworkErrorType : null);
        if (measure.Activity is { } activity)
        {
            if (outcome is not null && activity.IsAllDataRequested)
            {
                activity.SetTag(ServiceWorkerFetchEventOutcomeTagName, outcome);
            }

            if (errorType is not null)
            {
                SetError(activity, errorType, exception?.Message);
            }

            activity.Dispose();
        }

        if (measure.StartTimestamp != 0)
        {
            ServiceWorkerFetchEventDuration.Record(measure.GetElapsedTime().TotalSeconds, new KeyValuePair<string, object?>(ServiceWorkerFetchEventOutcomeTagName, outcome), new KeyValuePair<string, object?>(ErrorTypeTagName, errorType));
        }
    }

    /// <summary>
    /// Starts the measure of the start of a worker, which ends after the first run of its script (see <see cref="StopWorkerStart"/>).
    /// Its activity is not the current activity: the steps of the start enter it (see <see cref="EnterActivity"/>).
    /// </summary>
    public static Measure StartWorkerStart(string kind, Urls.UrlRecord url)
    {
        var previous = Activity.Current;
        var measure = Start(WorkerStartActivityName, WorkerStartDuration);
        if (measure.Activity is { } activity)
        {
            if (activity.IsAllDataRequested)
            {
                activity.SetTag(WorkerKindTagName, kind);
                SetUrlTags(activity, url);
            }

            Activity.Current = previous;
        }

        return measure;
    }

    public static void StopWorkerStart(in Measure measure, string kind, string outcome)
    {
        if (measure.Activity is { } activity)
        {
            activity.SetTag(WorkerOutcomeTagName, outcome);
            if (outcome is WorkerOutcomeFailed or WorkerOutcomeAbrupt)
            {
                activity.SetStatus(ActivityStatusCode.Error);
            }

            StopDetached(activity);
        }

        if (measure.StartTimestamp != 0)
        {
            WorkerStartDuration.Record(measure.GetElapsedTime().TotalSeconds, new KeyValuePair<string, object?>(WorkerKindTagName, kind), new KeyValuePair<string, object?>(WorkerOutcomeTagName, outcome));
        }
    }

    public static Measure StartPrint() => Start(PrintActivityName, PrintDuration);

    public static void StopPrint(in Measure measure, int pages, Exception? exception)
    {
        if (measure.Activity is { } activity)
        {
            if (exception is null && activity.IsAllDataRequested)
            {
                activity.SetTag(PrintPagesTagName, pages);
            }

            if (exception is not null)
            {
                SetError(activity, exception.GetType().FullName!, exception.Message);
            }

            activity.Dispose();
        }

        if (measure.StartTimestamp != 0)
        {
            PrintDuration.Record(measure.GetElapsedTime().TotalSeconds, new KeyValuePair<string, object?>(ErrorTypeTagName, exception?.GetType().FullName));
        }
    }
}
