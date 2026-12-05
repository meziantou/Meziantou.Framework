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

    internal const string ParseDurationName = "meziantou.framework.web_platform.parse.duration";
    internal const string RenderingUpdateDurationName = "meziantou.framework.web_platform.rendering_update.duration";
    internal const string LayoutDurationName = "meziantou.framework.web_platform.layout.duration";
    internal const string PaintDurationName = "meziantou.framework.web_platform.paint.duration";
    internal const string FetchDurationName = "meziantou.framework.web_platform.fetch.duration";
    internal const string RasterDurationName = "meziantou.framework.web_platform.raster.duration";
    internal const string ScriptDurationName = "meziantou.framework.web_platform.script.duration";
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

    internal const string TaskKindTask = "task";
    internal const string TaskKindScheduler = "scheduler";
    internal const string TaskKindIdle = "idle";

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

        public TimeSpan GetElapsedTime() => Stopwatch.GetElapsedTime(StartTimestamp);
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
            if (url.StartsWith("http:", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https:", StringComparison.OrdinalIgnoreCase) || url.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            {
                activity.SetTag(UrlFullTagName, url);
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
            var url = request.CurrentUrl;
            activity.SetTag(HttpMethodTagName, request.Method);
            activity.SetTag(UrlSchemeTagName, url.Scheme);

            // The data: URLs contain their body, and the blob: URLs are not meaningful outside of the page
            if (url.Scheme is "http" or "https" or "file")
            {
                activity.SetTag(UrlFullTagName, url.Serialize(excludeFragment: true));
            }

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
}
