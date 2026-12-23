using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Scripting;
using Meziantou.Framework.WebPlatform.Tests.Scripting;
using Microsoft.Extensions.Time.Testing;

namespace Meziantou.Framework.WebPlatform.Tests.JavaScript;

/// <summary>The performance timeline used by the scripts: User Timing, Navigation Timing, Long Tasks and the performance observers.</summary>
public sealed class PerformanceTimelineScriptTests : IDisposable
{
    private readonly BrowsingContextScope _contexts = new();
    private readonly List<ScriptError> _errors = [];
    private readonly RecordingLoader _loader = new();
    private readonly ScriptEngine _engine = TestScriptEngines.Create();

    public void Dispose()
    {
        _contexts.Dispose();
        TestScriptEngines.Dispose(_engine);
    }

    // Each read of the clock advances it by 1 ms: a script that waits for 60 ms of performance.now() runs for 60 ms
    private readonly FakeTimeProvider _clock = new() { AutoAdvanceAmount = TimeSpan.FromMilliseconds(1) };

    private Document Load(string html)
    {
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            DocumentLoader = _loader,
            TimeProvider = _clock,
            UnhandledScriptError = (_, error) => _errors.Add(error),
        });

        var document = context.Navigate("https://example.com/dir/page.html", _ => html);
        _contexts.EventLoop.RunUntilIdle();
        return document;
    }

    [Fact]
    public void Mark_Detail_IsAStructuredClone()
    {
        var document = Load("""
            <script>
              const detail = { value: 1 };
              const mark = performance.mark('a', { detail, startTime: 0 });
              detail.value = 2;
              const measure = performance.measure('m', { start: 'a', duration: 3, detail: [1, 2] });
              let error = '';
              try { new PerformanceMark('b', { detail: Symbol() }); } catch (e) { error = e.name; }
              document.title = JSON.stringify([
                mark instanceof PerformanceMark, mark.detail.value, mark.detail === mark.detail, performance.mark('c').detail, mark.toJSON().startTime,
                measure instanceof PerformanceMeasure, measure.detail, measure.startTime, measure.duration, error,
                performance.getEntriesByType('mark').map(entry => entry.name),
              ]);
            </script>
            """);

        Assert.Equal("""[true,1,true,null,0,true,[1,2],0,3,"DataCloneError",["a","c"]]""", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void PerformanceObserver_CallbackThisValue_IsTheObserver()
    {
        var document = Load("""
            <script>
              const observer = new PerformanceObserver(function (list, argument) {
                document.title = [this === observer, argument === observer, list.getEntries().map(entry => entry.entryType + ':' + entry.name)].join();
              });
              observer.observe({ entryTypes: ['mark', 'measure'] });
              performance.mark('a');
              performance.measure('m');
            </script>
            """);

        Assert.Equal("true,true,measure:m,mark:a", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void NavigationTiming_IsExposedToTheScripts()
    {
        var document = Load("""
            <script>
              const entry = performance.getEntriesByType('navigation')[0];
              window.onload = () => setTimeout(() => {
                const json = entry.toJSON();
                document.title = JSON.stringify([
                  entry instanceof PerformanceNavigationTiming, entry instanceof PerformanceResourceTiming, entry.name, entry.type, entry.startTime,
                  entry.duration === entry.loadEventEnd, json.type, json.domComplete === entry.domComplete, Array.isArray(entry.serverTiming),
                  performance.timing instanceof PerformanceTiming, performance.timing === performance.timing, performance.timing.loadEventEnd >= performance.timing.navigationStart,
                  performance.navigation.type === PerformanceNavigation.TYPE_NAVIGATE, Object.keys(performance.toJSON()).sort(),
                ]);
              });
            </script>
            """);

        Assert.Equal("""[true,true,"https://example.com/dir/page.html","navigate",0,true,"navigate",true,true,true,true,true,true,["interactionCount","navigation","timeOrigin","timing"]]""", document.Title);
        Assert.Empty(_errors);
    }

    private const string LongTaskScript = "const begin = performance.now(); while (performance.now() < begin + 60);";

    [Fact]
    public void LongTask_IsReportedToTheObservers()
    {
        var document = Load($$"""
            <script>
              const results = [];
              new PerformanceObserver(list => {
                for (const entry of list.getEntries()) {
                  const attribution = entry.attribution[0];
                  results.push(JSON.stringify([
                    entry instanceof PerformanceLongTaskTiming, entry.name, entry.entryType, Number.isInteger(entry.duration), entry.duration >= 50, entry.startTime > 0,
                    entry.attribution.length, attribution instanceof TaskAttributionTiming, attribution.name, attribution.entryType, attribution.containerType,
                    entry.toJSON().attribution[0].containerType, performance.getEntriesByType('longtask').length,
                    attribution.navigationId === entry.navigationId, !('id' in attribution),
                  ]));
                }
                document.title = results.join('|');
              }).observe({ type: 'longtask' });
              window.onload = () => setTimeout(() => { {{LongTaskScript}} });
            </script>
            """);

        Assert.Equal("""[true,"self","longtask",true,true,true,1,true,"unknown","taskattribution","window","window",0,true,true]""", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void LongTask_OfTheCodeAfterAnAwait_IsReported()
    {
        // The task that settles the promise of the fetch only runs the rest of the function
        _loader.Resources["https://example.com/data"] = new DocumentResource("data");
        var document = Load($$"""
            <script>
              new PerformanceObserver(list => document.title = list.getEntries().map(entry => entry.name)).observe({ type: 'longtask' });
              (async () => {
                await fetch('https://example.com/data');
                {{LongTaskScript}}
              })();
            </script>
            """);

        Assert.Equal("self", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void LongTask_ShortTasks_AreNotReported()
    {
        var document = Load("""
            <script>
              document.title = PerformanceObserver.supportedEntryTypes.includes('longtask');
              new PerformanceObserver(list => document.title += list.getEntries().length).observe({ type: 'longtask' });
              window.onload = () => setTimeout(() => {
                const begin = performance.now();
                while (performance.now() < begin + 40);
              });
            </script>
            """);

        Assert.Equal("true", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void LongTask_BeforeTheObserver_IsBuffered()
    {
        var document = Load($$"""
            <script>
              {{LongTaskScript}}
              setTimeout(() => new PerformanceObserver(list => document.title = list.getEntries().map(entry => entry.name)).observe({ type: 'longtask', buffered: true }));
            </script>
            """);

        Assert.Equal("self", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void LongTask_InAnIframe_IsAttributedToItsContainer()
    {
        var document = Load($$"""
            <script>
              new PerformanceObserver(list => {
                const entry = list.getEntries()[0];
                const attribution = entry.attribution[0];
                document.title = [entry.name, attribution.containerType, attribution.containerId, attribution.containerName, attribution.containerSrc].join();
              }).observe({ type: 'longtask' });
            </script>
            <iframe id="frame-id" name="frame-name" srcdoc="<script>{{LongTaskScript}}</script>"></iframe>
            """);

        Assert.Equal("same-origin-descendant,iframe,frame-id,frame-name,", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void LongTask_OfAnIframe_HasTheAttributesOfItsContainerInItsOwnTimeline()
    {
        var document = Load($$"""
            <iframe id="frame-id" name="frame-name" srcdoc="<script>
              new PerformanceObserver(list => {
                const entry = list.getEntries()[0];
                const attribution = entry.attribution[0];
                parent.document.title = [entry.name, attribution.containerType, attribution.containerId, attribution.containerName, attribution.containerSrc].join();
              }).observe({ type: 'longtask' });
              setTimeout(() => { {{LongTaskScript}} });
            </script>"></iframe>
            """);

        Assert.Equal("self,iframe,frame-id,frame-name,", document.Title);
        Assert.Empty(_errors);
    }

    // The container of the culprit is an element of a cross-origin document: the observer sees the first container on the path
    [Fact]
    public void LongTask_InAnIframeNestedInACrossOriginIframe_IsAttributedToTheContainerOfTheObserverDocument()
    {
        _loader.Resources["https://other.example/b"] = new DocumentResource("""<iframe id="inner" name="inner-name" src="https://other.example/c"></iframe>""") { Headers = [new("Content-Type", "text/html; charset=utf-8")] };
        _loader.Resources["https://other.example/c"] = new DocumentResource($"<script>{LongTaskScript}</script>") { Headers = [new("Content-Type", "text/html; charset=utf-8")] };
        var document = Load("""
            <script>
              new PerformanceObserver(list => {
                const entry = list.getEntries()[0];
                const attribution = entry.attribution[0];
                document.title = [entry.name, attribution.containerType, attribution.containerId, attribution.containerName, attribution.containerSrc].join();
              }).observe({ type: 'longtask' });
            </script>
            <iframe id="outer" name="outer-name" src="https://other.example/b"></iframe>
            """);

        Assert.Equal("cross-origin-descendant,iframe,outer,outer-name,https://other.example/b", document.Title);
        Assert.Empty(_errors);
    }

    // The container of a same-origin culprit is an element of a cross-origin document: it is not exposed to the observer
    [Theory]
    [InlineData(false, "same-origin,window,,,")]
    [InlineData(true, "same-origin-ancestor,window,,,")]
    public void LongTask_OfASameOriginWindowInACrossOriginDocument_DoesNotExposeItsContainer(bool nested, string expected)
    {
        _loader.Resources["https://other.example/observer"] = new DocumentResource("""
            <script>
              new PerformanceObserver(list => {
                const entry = list.getEntries()[0];
                const attribution = entry.attribution[0];
                top.postMessage([entry.name, attribution.containerType, attribution.containerId, attribution.containerName, attribution.containerSrc].join(), '*');
              }).observe({ type: 'longtask' });
            </script>
            """) { Headers = [new("Content-Type", "text/html; charset=utf-8")] };
        _loader.Resources["https://other.example/culprit"] = new DocumentResource((nested ? """<iframe src="https://other.example/observer"></iframe>""" : "") + $"<script>onmessage = () => {{ {LongTaskScript} }};</script>") { Headers = [new("Content-Type", "text/html; charset=utf-8")] };
        var document = Load((nested ? "" : """<iframe src="https://other.example/observer"></iframe>""") + """
            <iframe id="secret-id" name="secret-name" src="https://other.example/culprit"></iframe>
            <script>
              onmessage = e => document.title = e.data;
              onload = () => document.getElementById('secret-id').contentWindow.postMessage('go', '*');
            </script>
            """);

        for (var i = 0; i < 10 && document.Title.Length == 0; i++)
        {
            _contexts.EventLoop.RunUntilIdle();
        }

        Assert.Equal(expected, document.Title);
        Assert.Empty(_errors);
    }

    [Theory]
    [InlineData(204)]
    [InlineData(205)]
    public void ResourceTiming_OfAnIframeNavigationWithoutDocument_HasTheStatusOfTheResponse(int status)
    {
        _loader.Resources["https://example.com/dir/frame"] = new DocumentResource("") { StatusCode = status, Headers = [new("Content-Type", "text/html; charset=utf-8")] };
        var document = Load("<iframe src=frame></iframe>");

        var entry = Assert.Single(document.DefaultView!.Performance.GetEntriesByType("resource").Cast<PerformanceResourceTiming>());
        Assert.Equal("https://example.com/dir/frame", entry.Name);
        Assert.Equal(status, entry.ResponseStatus);
        Assert.Equal("text/html", entry.ContentType);
    }

    [Fact]
    public void ResourceTiming_OfTheStaticImportsOfAModuleWorker_IsInTheTimelineOfItsCreator()
    {
        DocumentResource Script(string content) => new(content) { Headers = [new("Content-Type", "text/javascript")] };
        _loader.Resources["https://example.com/dir/worker.mjs"] = Script("import './static.mjs'; await import('./dynamic.mjs'); postMessage(performance.getEntriesByType('resource').map(e => e.name.split('/').pop()).join());");
        _loader.Resources["https://example.com/dir/static.mjs"] = Script("");
        _loader.Resources["https://example.com/dir/dynamic.mjs"] = Script("");
        var document = Load("""
            <script>
              new Worker('worker.mjs', { type: 'module' }).onmessage = e => document.title = performance.getEntriesByType('resource').map(e => e.name.split('/').pop()).sort().join() + '|' + e.data;
            </script>
            """);

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        while (document.Title.Length == 0 && stopwatch.Elapsed < TimeSpan.FromSeconds(30))
        {
            _contexts.EventLoop.RunUntilIdle();
            Thread.Sleep(5);
        }

        Assert.Equal("static.mjs,worker.mjs|dynamic.mjs", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void LongTask_CanBeObservedByTheHost()
    {
        var document = Load("<p>");

        #region WebPlatform_LongTasks
        var window = document.DefaultView!;
        var longTasks = new List<string>();
        var observer = new PerformanceObserver(window, (entries, _, _) =>
        {
            foreach (var entry in entries.GetEntriesByType("longtask").Cast<PerformanceLongTaskTiming>())
            {
                // e.g. "self: 60 ms" for a script of the window, "same-origin-descendant: 60 ms (iframe #ad)" for an iframe
                var container = entry.Attribution[0];
                longTasks.Add(container.ContainerType == "window" ? $"{entry.Name}: {entry.Duration} ms" : $"{entry.Name}: {entry.Duration} ms ({container.ContainerType} #{container.ContainerId})");
            }
        });
        observer.Observe(new PerformanceObserverInit { Type = "longtask", Buffered = true });
        #endregion

        TestScriptEngines.Evaluate(_engine, window, "setTimeout(() => { " + LongTaskScript + " })");
        _contexts.EventLoop.RunUntilIdle();

        var longTask = Assert.Single(longTasks);
        Assert.StartsWith("self: ", longTask, StringComparison.Ordinal);
        Assert.Empty(_errors);
    }

    [Fact]
    public void LongAnimationFrame_Timer_ReportsTheScript()
    {
        var document = Load($$"""
            <script>
              new PerformanceObserver(list => {
                const entry = list.getEntries()[0];
                const script = entry.scripts[0];
                document.title = JSON.stringify([
                  entry.entryType, entry.name, entry.duration >= 60, entry.renderStart === 0 || entry.renderStart >= entry.startTime + 60, entry.blockingDuration > 0, entry.scripts.length,
                  script.entryType, script.invokerType, script.invoker, script.sourceFunctionName, script.sourceURL, script.sourceLine > 0, script.windowAttribution, script.window === window,
                ]);
              }).observe({ type: 'long-animation-frame' });
              window.onload = () => setTimeout(function busy() { {{LongTaskScript}} });
            </script>
            """);

        Assert.Equal("""["long-animation-frame","long-animation-frame",true,true,true,1,"script","user-callback","TimerHandler:setTimeout","busy","https://example.com/dir/page.html",true,"self",true]""", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void LongAnimationFrame_EventListener_IsNamedAfterItsTarget()
    {
        var document = Load($$"""
            <img id="image">
            <script>
              new PerformanceObserver(list => {
                document.title = list.getEntries().flatMap(entry => entry.scripts.map(script => script.invokerType + ' ' + script.invoker)).join();
              }).observe({ type: 'long-animation-frame' });
              const image = document.getElementById('image');
              image.addEventListener('custom', () => { {{LongTaskScript}} });
              window.onload = () => setTimeout(() => image.dispatchEvent(new Event('custom')));
            </script>
            """);

        Assert.Equal("user-callback TimerHandler:setTimeout", document.Title);
        Assert.Empty(_errors);
    }

    [Theory]
    [InlineData("requestAnimationFrame(() => {});", "descendant")]
    [InlineData("", "")]
    public void LongAnimationFrame_SameOriginIframe_IsReportedToTheRootWhenTheRenderingIsUpdated(string script, string expected)
    {
        // The window runs no script in the frame: the frame is only the one of its same-origin descendant
        var document = Load($$"""
            <script>
              new PerformanceObserver(list => {
                document.title = list.getEntries().flatMap(entry => entry.startTime <= window.busyTime && window.busyTime <= entry.startTime + entry.duration ? entry.scripts.map(script => script.windowAttribution) : 'other').join();
              }).observe({ type: 'long-animation-frame' });
            </script>
            <iframe srcdoc="<script>setTimeout(() => { {{script}} parent.busyTime = parent.performance.now(); {{LongTaskScript}} }, 20);</script>"></iframe>
            """);

        Assert.Equal(expected, document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void LongAnimationFrame_ShortTask_IsNotReported()
    {
        var document = Load("""
            <script>
              window.onload = () => setTimeout(() => {
                const begin = performance.now();
                while (performance.now() < begin + 10);
                setTimeout(() => document.title = performance.getEntriesByType('long-animation-frame').length);
              });
            </script>
            """);

        Assert.Equal("0", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void LongAnimationFrame_BeforeTheObserver_IsBuffered()
    {
        var document = Load($$"""
            <script>
              {{LongTaskScript}}
              setTimeout(() => new PerformanceObserver(list => document.title = list.getEntries().map(entry => entry.scripts.map(script => script.invokerType))).observe({ type: 'long-animation-frame', buffered: true }));
            </script>
            """);

        Assert.Equal("classic-script", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void LongAnimationFrame_CanBeObservedByTheHost()
    {
        var document = Load("<p>");

        #region WebPlatform_LongAnimationFrames
        var window = document.DefaultView!;
        var frames = new List<string>();
        var observer = new PerformanceObserver(window, (entries, _, _) =>
        {
            foreach (var entry in entries.GetEntriesByType("long-animation-frame").Cast<PerformanceLongAnimationFrameTiming>())
            {
                // e.g. "60 ms: TimerHandler:setTimeout (busy)", "busy" being the name of the function
                var scripts = entry.Scripts.Select(script => $"{script.Invoker} ({script.SourceFunctionName})");
                frames.Add($"{entry.Duration} ms: {string.Join(", ", scripts)}");
            }
        });
        observer.Observe(new PerformanceObserverInit { Type = "long-animation-frame", Buffered = true });
        #endregion

        TestScriptEngines.Evaluate(_engine, window, "setTimeout(function busy() { " + LongTaskScript + " })");
        _contexts.EventLoop.RunUntilIdle();

        var frame = Assert.Single(frames);
        Assert.EndsWith(" ms: TimerHandler:setTimeout (busy)", frame, StringComparison.Ordinal);
        Assert.Empty(_errors);
    }
}
