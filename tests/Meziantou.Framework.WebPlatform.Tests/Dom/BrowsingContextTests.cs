extern alias MeziantouFramework;

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using MeziantouFramework::Meziantou.Framework.Diagnostics;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Formatting;
using Meziantou.Framework.WebPlatform.Tests.Scripting;
using Meziantou.Framework.WebPlatform.Urls;
using Microsoft.Extensions.Time.Testing;

namespace Meziantou.Framework.WebPlatform.Tests.Dom;

public sealed class BrowsingContextTests
{
    [Fact]
    public void ReadmeExample_ParseAndQuery()
    {
        #region WebPlatform_ParseAndQuery
        var document = HtmlDocumentParser.ParseDocument("""
            <style>.important { color: red; font-weight: bold }</style>
            <ul>
              <li><a href="https://example.com/a" class="important">A</a>
              <li><a href="/b" style="color: blue">B</a>
            </ul>
            """);

        // CSS selectors, with typed overloads and LINQ
        var links = document.QuerySelectorAll<HtmlAnchorElement>("li > a");
        var external = links.Where(a => a.Href.StartsWith("https:", StringComparison.Ordinal)).Select(a => a.TextContent);
        var first = document.GetElementsByTagName("li")[0];
        Assert.Equal(["A"], external);
        Assert.Same(first, links[0].ParentElement);

        // XPath
        var result = document.Evaluate("//a[@class='important']", document, type: XPathResult.FirstOrderedNodeType);
        var important = (Element?)result.SingleNodeValue;
        Assert.Equal("A", important?.TextContent);

        // Inline style (style attribute)
        var color = links[1].Style.GetPropertyValue("color");
        Assert.Equal("blue", color);
        #endregion
    }

    [Fact]
    public void ReadmeExample_ComputedStyle()
    {
        #region WebPlatform_ComputedStyle
        var html = """
            <style>.important { color: red; font-weight: bold }</style>
            <p class="important">Hello</p>
            """;

        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            Viewport = new ViewportOptions { Width = 1280, Height = 720 }, // optional, 800x600 by default
        });

        var document = context.Navigate("https://example.com/", _ => html);
        var style = context.Window.GetComputedStyle(document.QuerySelector(".important")!);
        Assert.Equal("rgb(255, 0, 0)", style.Color);
        Assert.Equal("700", style.GetPropertyValue("font-weight"));
        #endregion
    }

    [Fact]
    public void ReadmeExample_UpdateDom()
    {
        #region WebPlatform_UpdateDom
        var document = HtmlDocumentParser.ParseDocument("""
            <ul>
              <li><a href="/a">A</a>
              <li><a href="/b">B</a>
            </ul>
            """);
        var list = document.QuerySelector("ul")!;

        // Create elements
        var item = document.CreateElement<HtmlLIElement>();
        var link = document.CreateElement<HtmlAnchorElement>();
        link.Href = "/c";
        link.TextContent = "C";
        link.ClassList.Add("important");
        link.SetAttribute("data-id", "3");
        item.Append(link);
        list.Append(item);

        // Parse markup into an element, edit the styles, remove nodes
        list.InsertAdjacentHtml("beforeend", "<li><a href=/d>D</a>");
        link.Style.SetProperty("text-decoration", "underline");
        document.QuerySelector("a[href='/b']")?.Remove();

        // Serialize the document
        var html = document.GetHtml();
        var indented = document.ToHtml(new HtmlPrettyFormatter());
        var minified = document.ToHtml(new HtmlMinifyFormatter());
        Assert.StartsWith("<html><head></head><body><ul>", html, StringComparison.Ordinal);
        Assert.Equal("""
            <html>
              <head></head>
              <body>
                <ul>
                  <li>
                    <a href="/a">A</a>
                  </li>
                  <li></li>
                  <li>
                    <a href="/c" class="important" data-id="3" style="text-decoration: underline;">C</a>
                  </li>
                  <li>
                    <a href="/d">D</a>
                  </li>
                </ul>
              </body>
            </html>
            """, indented);
        Assert.Equal("""<ul><li><a href=/a>A</a><li><li><a href=/c class=important data-id=3 style="text-decoration: underline;">C</a><li><a href=/d>D</a></ul>""", minified);
        #endregion
    }

    [Fact]
    public void ReadmeExample_Telemetry()
    {
        #region WebPlatform_Telemetry
        // Collect the activities of the current test only (ScopedActivityListener is in Meziantou.Framework)
        using var listener = new ScopedActivityListener(new ScopedActivityListenerOptions
        {
            SourceNames = ["Meziantou.Framework.WebPlatform"],
            SamplingResult = ActivitySamplingResult.AllDataAndRecorded,
        });

        HtmlDocumentParser.ParseDocument("<p>Hello</p>");

        using var context = new BrowsingContext();
        var document = context.Navigate("https://example.com/", _ => "<p style='width: 100px'>Hello</p>");

        // Reading the geometry forces a layout
        var width = document.QuerySelector("p")!.GetBoundingClientRect().Width;
        Assert.Equal(100, width);

        var parse = listener.Activities.First(activity => activity.OperationName == "webplatform.parse");
        Assert.Equal("html", parse.GetTagItem("webplatform.document.type"));
        Assert.Equal(12, parse.GetTagItem("webplatform.parse.input_length"));

        var layout = listener.Activities.Last(activity => activity.OperationName == "webplatform.layout");
        Assert.Equal(false, layout.GetTagItem("webplatform.layout.in_rendering_update"));
        Assert.Equal("build", layout.GetTagItem("webplatform.layout.box_tree"));
        #endregion
    }

    [Fact]
    public void Telemetry_TracesTheRenderingUpdatesAndThePaintings()
    {
        using var listener = new ScopedActivityListener(new ScopedActivityListenerOptions
        {
            SourceNames = ["Meziantou.Framework.WebPlatform"],
            SamplingResult = ActivitySamplingResult.AllDataAndRecorded,
        });

        var clock = new FakeTimeProvider();
        using var context = new BrowsingContext(new BrowsingContextOptions { TimeProvider = clock });
        var document = Load(context, "<div style='width: 10px; height: 10px; background: red'></div>");

        // A document laid out once is laid out again by the next rendering update after its styles change
        document.GetLayoutEngine().EnsureLayout();
        ((HtmlElement)document.QuerySelector("div")!).Style.SetProperty("width", "20px");
        context.EventLoop.RequestRenderingUpdate();
        clock.Advance(TimeSpan.FromSeconds(1));
        context.EventLoop.RunUntilIdle();
        var displayList = document.GetDisplayList();

        Assert.NotNull(displayList);
        Assert.Contains(listener.Activities, activity => activity.OperationName == "webplatform.rendering_update");
        Assert.Contains(listener.Activities, activity => activity.OperationName == "webplatform.layout" && Equals(activity.GetTagItem("webplatform.layout.in_rendering_update"), true));
        var paint = listener.Activities.Last(activity => activity.OperationName == "webplatform.paint");
        Assert.Equal("viewport", paint.GetTagItem("webplatform.paint.kind"));
        Assert.Equal(displayList.Count, paint.GetTagItem("webplatform.paint.display_list_items"));
    }

    [Fact]
    public void Telemetry_TracesTheParseErrors()
    {
        using var listener = new ScopedActivityListener(new ScopedActivityListenerOptions
        {
            SourceNames = ["Meziantou.Framework.WebPlatform"],
            SamplingResult = ActivitySamplingResult.AllDataAndRecorded,
        });

        Assert.Throws<System.Xml.XmlException>(() => XmlDocumentParser.ParseDocument("<a>"));

        var parse = Assert.Single(listener.Activities);
        Assert.Equal("webplatform.parse", parse.OperationName);
        Assert.Equal("xml", parse.GetTagItem("webplatform.document.type"));
        Assert.Equal(ActivityStatusCode.Error, parse.Status);
        Assert.Equal(typeof(System.Xml.XmlException).FullName, parse.GetTagItem("error.type"));
    }

    [Fact]
    public void Telemetry_RecordsTheDurations()
    {
        var measurements = new ConcurrentQueue<(string Instrument, object? DocumentType)>();
        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == "Meziantou.Framework.WebPlatform")
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        meterListener.SetMeasurementEventCallback<double>((instrument, value, tags, state) =>
        {
            object? documentType = null;
            foreach (var tag in tags)
            {
                if (tag.Key == "webplatform.document.type")
                {
                    documentType = tag.Value;
                }
            }

            measurements.Enqueue((instrument.Name, documentType));
        });
        meterListener.Start();

        XmlDocumentParser.ParseDocument("<root />");
        using var context = new BrowsingContext();
        var document = Load(context, "<p>Hello</p>");
        document.QuerySelector("p")!.GetBoundingClientRect();

        // (the other tests that run meanwhile may record measurements too)
        Assert.Contains(("meziantou.framework.web_platform.parse.duration", (object?)"xml"), measurements);
        Assert.Contains(measurements, measurement => measurement.Instrument == "meziantou.framework.web_platform.layout.duration");
    }

    [Fact]
    public void Telemetry_TracesTheScripts()
    {
        using var listener = new ScopedActivityListener(new ScopedActivityListenerOptions
        {
            SourceNames = ["Meziantou.Framework.WebPlatform"],
            SamplingResult = ActivitySamplingResult.AllDataAndRecorded,
        });

        using var engine = TestScriptEngines.CreateDisposable();
        using var context = new BrowsingContext(new BrowsingContextOptions { ScriptEngine = engine });
        var metrics = context.EventLoop.EnableMetrics();
        Load(context, "<p>Hello</p><script>var width = document.querySelector('p').getBoundingClientRect().width;</script><script>throw new Error('boom');</script>");

        var scripts = listener.Activities.Where(activity => activity.OperationName == "webplatform.script").ToArray();
        Assert.Equal(2, scripts.Length);
        Assert.All(scripts, script => Assert.Equal("classic", script.GetTagItem("webplatform.script.type")));
        Assert.All(scripts, script => Assert.Equal("https://example.com/dir/page.html", script.GetTagItem("url.full")));
        Assert.Equal(ActivityStatusCode.Unset, scripts[0].Status);
        Assert.Equal(ActivityStatusCode.Error, scripts[1].Status);

        // The layout forced by the script is a child of the activity of the script
        Assert.Contains(listener.Activities, activity => activity.OperationName == "webplatform.layout" && activity.ParentSpanId == scripts[0].SpanId);

        Assert.True(metrics.ScriptDuration > TimeSpan.Zero);
        Assert.True(metrics.TaskDuration > TimeSpan.Zero);
        Assert.True(metrics.LayoutCount > 0);
        Assert.True(metrics.LayoutDuration > TimeSpan.Zero);

        context.EventLoop.DisableMetrics();
        Assert.Null(context.EventLoop.Metrics);
    }

    [Fact]
    public void Telemetry_TracesTheNavigations()
    {
        using var listener = new ScopedActivityListener(new ScopedActivityListenerOptions
        {
            SourceNames = ["Meziantou.Framework.WebPlatform"],
            SamplingResult = ActivitySamplingResult.AllDataAndRecorded,
        });

        using var engine = TestScriptEngines.CreateDisposable();
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            ScriptEngine = engine,
            DocumentLoader = new DelegateDocumentLoader((_, _) => ValueTask.FromResult<DocumentResource?>(new DocumentResource("<p>child</p>"))),
        });
        Load(context, "<iframe src='child.html'></iframe><script>var x = 1;</script>");

        // The navigation ends once the document is completely loaded, after its load event
        var navigations = listener.Activities.Where(activity => activity.OperationName == "webplatform.navigation").ToArray();
        var top = Assert.Single(navigations, activity => Equals(activity.GetTagItem("webplatform.navigation.top_level"), true));
        Assert.Equal("https://example.com/dir/page.html", top.GetTagItem("url.full"));
        Assert.Equal("replace", top.GetTagItem("webplatform.navigation.type"));
        Assert.Equal("completed", top.GetTagItem("webplatform.navigation.outcome"));
        Assert.Equal(["webplatform.navigation.response", "webplatform.navigation.dom_content_loaded"], top.Events.Select(e => e.Name));

        // The parsing of the document, and the scripts it runs, are part of the navigation
        var parse = Assert.Single(listener.Activities, activity => activity.OperationName == "webplatform.parse" && activity.ParentSpanId == top.SpanId);
        Assert.Contains(listener.Activities, activity => activity.OperationName == "webplatform.script" && activity.ParentSpanId == parse.SpanId);

        var child = Assert.Single(navigations, activity => Equals(activity.GetTagItem("webplatform.navigation.top_level"), false));
        Assert.Equal("https://example.com/dir/child.html", child.GetTagItem("url.full"));
        Assert.Equal("completed", child.GetTagItem("webplatform.navigation.outcome"));

        // A response without a document (204) ends the navigation
        context.Navigate("https://example.com/empty", _ => new DocumentResource("") { StatusCode = 204 });
        var empty = listener.Activities.Last(activity => activity.OperationName == "webplatform.navigation");
        Assert.Equal("https://example.com/empty", empty.GetTagItem("url.full"));
        Assert.Equal("no_document", empty.GetTagItem("webplatform.navigation.outcome"));
        Assert.Null(Activity.Current);
    }

    // As the OpenTelemetry semantic conventions require, the credentials of the URLs are not traced; as in System.Net.Http, the query is not traced either
    [Fact]
    public void Telemetry_RedactsTheCredentialsAndTheQueryOfTheUrls()
    {
        using var listener = new ScopedActivityListener(new ScopedActivityListenerOptions
        {
            SourceNames = ["Meziantou.Framework.WebPlatform"],
            SamplingResult = ActivitySamplingResult.AllDataAndRecorded,
        });

        using var engine = TestScriptEngines.CreateDisposable();
        using var context = new BrowsingContext(new BrowsingContextOptions { ScriptEngine = engine });
        Load(context, "<script>var x = 1;</script>", "https://user:password@example.com/page.html?token=secret#fragment");
        Load(context, "<p>a</p>", "https://example.com/other.html?");

        var navigations = listener.Activities.Where(activity => activity.OperationName == "webplatform.navigation").ToArray();
        Assert.Equal(["https://REDACTED:REDACTED@example.com/page.html?*", "https://example.com/other.html?"], navigations.Select(activity => activity.GetTagItem("url.full")));
        var script = Assert.Single(listener.Activities, activity => activity.OperationName == "webplatform.script");
        Assert.Equal("https://REDACTED:REDACTED@example.com/page.html?*", script.GetTagItem("url.full"));
    }

    [Fact]
    public void Telemetry_TracesTheLayoutPhases()
    {
        using var listener = new ScopedActivityListener(new ScopedActivityListenerOptions
        {
            SourceNames = ["Meziantou.Framework.WebPlatform"],
            SamplingResult = ActivitySamplingResult.AllDataAndRecorded,
        });

        using var context = new BrowsingContext();
        var document = context.Navigate("https://example.com/", _ => "<p>Hello</p>");
        _ = document.QuerySelector("p")!.GetBoundingClientRect();

        // The box tree (the computed styles and the boxes) and each layout pass are children of the layout
        var layout = listener.Activities.Last(activity => activity.OperationName == "webplatform.layout");
        var boxTree = Assert.Single(listener.Activities, activity => activity.OperationName == "webplatform.layout.box_tree" && activity.ParentSpanId == layout.SpanId);
        Assert.Equal("build", boxTree.GetTagItem("webplatform.layout.box_tree"));
        var passes = listener.Activities.Where(activity => activity.OperationName == "webplatform.layout.pass" && activity.ParentSpanId == layout.SpanId).ToArray();
        Assert.NotEmpty(passes);
        Assert.Equal(layout.GetTagItem("webplatform.layout.passes"), passes.Length);
        Assert.All(passes, pass => Assert.True(pass.StartTimeUtc >= boxTree.StartTimeUtc + boxTree.Duration));

        // A layout that reuses the box tree has no box tree activity
        document.QuerySelector("p")!.SetAttribute("style", "width: 50px");
        _ = document.QuerySelector("p")!.GetBoundingClientRect();
        var relayout = listener.Activities.Last(activity => activity.OperationName == "webplatform.layout");
        Assert.NotEqual(layout.SpanId, relayout.SpanId);
        Assert.Equal(relayout.GetTagItem("webplatform.layout.box_tree") is "reuse" ? 0 : 1, listener.Activities.Count(activity => activity.OperationName == "webplatform.layout.box_tree" && activity.ParentSpanId == relayout.SpanId));
        Assert.Null(Activity.Current);
    }

    [Fact]
    public void Telemetry_TracesTheInputEventsAndTheStyleSheets()
    {
        using var listener = new ScopedActivityListener(new ScopedActivityListenerOptions
        {
            SourceNames = ["Meziantou.Framework.WebPlatform"],
            SamplingResult = ActivitySamplingResult.AllDataAndRecorded,
        });

        using var context = new BrowsingContext();
        const string Css = "body { margin: 0 } button { display: block; width: 100px; height: 40px }";
        var document = Load(context, "<style>" + Css + "</style><button>Save</button>");
        document.QuerySelector("button")!.AddEventListener("click", e => e.PreventDefault());
        context.Input.Mouse.Move(50, 20);
        context.Input.Mouse.Down();
        context.Input.Mouse.Up();

        var styleSheet = Assert.Single(listener.Activities, activity => activity.OperationName == "webplatform.stylesheet.parse" && Equals(activity.GetTagItem("webplatform.stylesheet.input_length"), Css.Length));
        Assert.Equal(2, styleSheet.GetTagItem("webplatform.stylesheet.rules"));

        // The trusted events of the interactions are traced (not the moves), with their default actions
        var events = listener.Activities.Where(activity => activity.OperationName == "webplatform.input_event").ToArray();
        Assert.Contains(events, activity => Equals(activity.GetTagItem("webplatform.event.type"), "mousedown"));
        Assert.DoesNotContain(events, activity => Equals(activity.GetTagItem("webplatform.event.type"), "mousemove"));
        var click = Assert.Single(events, activity => Equals(activity.GetTagItem("webplatform.event.type"), "click"));
        Assert.Equal(true, click.GetTagItem("webplatform.event.canceled"));
    }

    [Fact]
    public void Telemetry_RecordsTheTasksOfTheEventLoop()
    {
        var durations = new ConcurrentQueue<object?>();
        var queuedTasks = new ConcurrentQueue<long>();
        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == "Meziantou.Framework.WebPlatform" && instrument.Name.StartsWith("meziantou.framework.web_platform.event_loop.", StringComparison.Ordinal))
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        meterListener.SetMeasurementEventCallback<double>((instrument, value, tags, state) =>
        {
            foreach (var tag in tags)
            {
                if (tag.Key == "webplatform.task.kind")
                {
                    durations.Enqueue(tag.Value);
                }
            }
        });
        meterListener.SetMeasurementEventCallback<long>((instrument, value, tags, state) => queuedTasks.Enqueue(value));
        meterListener.Start();

        using var context = new BrowsingContext();
        var ran = 0;
        for (var i = 0; i < 3; i++)
        {
            context.EventLoop.QueueTask(() => ran++);
        }

        // The gauge counts the tasks of all the event loops (the other tests that run meanwhile have some too)
        meterListener.RecordObservableInstruments();
        Assert.True(queuedTasks.Max() >= 3);

        context.EventLoop.RunUntilIdle();
        Assert.Equal(3, ran);
        Assert.Contains("task", durations);
    }

    private static Document Load(BrowsingContext context, string html, string url = "https://example.com/dir/page.html")
    {
        var document = context.Navigate(url, _ => html);
        context.EventLoop.RunUntilIdle();
        return document;
    }

    [Fact]
    public void ParsedDocument_HasNoBrowsingContext()
    {
        var document = HtmlDocumentParser.ParseDocument("<iframe srcdoc='<p>x</p>'></iframe>");
        Assert.Null(document.DefaultView);
        Assert.Null(document.Location);
        Assert.Equal(DocumentReadyState.Complete, document.ReadyState);

        var iframe = (HtmlIFrameElement)document.QuerySelector("iframe")!;
        Assert.Null(iframe.ContentDocument);
        Assert.Null(iframe.ContentWindow);
    }

    [Fact]
    public void InitialAboutBlankDocument()
    {
        using var context = new BrowsingContext();
        var document = context.Document;
        Assert.Equal("about:blank", document.Url);
        Assert.Same(context.Window, document.DefaultView);
        Assert.Same(document, context.Window.Document);
        Assert.Equal("BackCompat", document.CompatMode);
        Assert.NotNull(document.Body);
        Assert.Same(context.Window, context.Window.Top);
        Assert.Same(context.Window, context.Window.Parent);
        Assert.Null(context.Window.FrameElement);
        Assert.Null(context.Window.Opener);
        Assert.False(context.Window.Closed);
        Assert.Equal("null", context.Window.Origin);
    }

    [Fact]
    public async Task Navigate_StreamedResponse_IsParsedAsItsChunksArrive()
    {
        using var context = new BrowsingContext();
        var chunks = System.Threading.Channels.Channel.CreateUnbounded<ReadOnlyMemory<byte>>();
        var document = context.Navigate("https://example.com/", _ => new DocumentResource("<p id=a>caf\u00E9 "u8[..^2].ToArray())
        {
            Headers = [new("Content-Type", "text/html; charset=utf-8")],
            RemainingContentBytes = chunks.Reader.ReadAllAsync(),
        });

        // The parser waits for the next chunk: a character split between two chunks is decoded once complete
        context.EventLoop.RunUntilIdle();
        Assert.Equal("caf", document.GetElementById("a")!.TextContent);
        Assert.Equal(DocumentReadyState.Loading, document.ReadyState);

        chunks.Writer.TryWrite("\u00E9 "u8[^2..].ToArray());
        chunks.Writer.TryWrite("<p id=b>b"u8.ToArray());
        await context.EventLoop.RunUntilAsync(() => document.GetElementById("b") is not null, TestContext.Current.CancellationToken);
        Assert.Equal("caf\u00E9 ", document.GetElementById("a")!.TextContent);
        Assert.Equal(DocumentReadyState.Loading, document.ReadyState);

        chunks.Writer.Complete();
        await context.EventLoop.RunUntilIdleAsync(TestContext.Current.CancellationToken);
        Assert.Equal("b", document.GetElementById("b")!.TextContent);
        Assert.Equal(DocumentReadyState.Complete, document.ReadyState);
    }

    // The bytes are not prescanned again for each chunk while the XML declaration that starts them has not ended
    [Fact(DisableParallelization = true)]
    public void Navigate_StreamedResponse_LongXmlDeclaration_SniffedInLinearTime()
    {
        using var context = new BrowsingContext();
        var chunks = System.Threading.Channels.Channel.CreateUnbounded<ReadOnlyMemory<byte>>();
        var document = context.Navigate("https://example.com/", _ => new DocumentResource("<?xml"u8.ToArray())
        {
            Headers = [new("Content-Type", "text/html")],
            RemainingContentBytes = chunks.Reader.ReadAllAsync(),
        });

        var chunk = new byte[100];
        chunk.AsSpan().Fill((byte)'a');
        for (var i = 0; i < 20_000; i++)
        {
            chunks.Writer.TryWrite(chunk);
        }

        chunks.Writer.TryWrite(" encoding='utf-8'?><p id=b>café"u8.ToArray());
        chunks.Writer.Complete();

        // The chunks are received by the tasks of the event loop: it runs on the thread whose CPU time is measured
        var (text, characterSet) = CpuTimeBudget.Run("Sniffing a long XML declaration", TimeSpan.FromSeconds(5), () =>
        {
            RunUntilIdleOnCurrentThread(context.EventLoop);
            return (document.GetElementById("b")!.TextContent, document.CharacterSet);
        });
        Assert.Equal(("café", "UTF-8"), (text, characterSet));
    }

    [Theory(DisableParallelization = true)]
    [InlineData("<p>some text of a paragraph\n")]
    [InlineData("a")]
    public void Navigate_StreamedResponse_ManyChunks_AreNotCopiedForEachChunk(string content)
    {
        const int Length = 4_000_000;
        var bytes = Encoding.UTF8.GetBytes("<!DOCTYPE html><body><pre>" + string.Concat(Enumerable.Repeat(content, Length / content.Length)));
        using var context = new BrowsingContext();
        var chunks = System.Threading.Channels.Channel.CreateUnbounded<ReadOnlyMemory<byte>>();
        var document = context.Navigate("https://example.com/", _ => new DocumentResource(bytes.AsMemory(0, 16384))
        {
            Headers = [new("Content-Type", "text/html; charset=utf-8")],
            RemainingContentBytes = chunks.Reader.ReadAllAsync(),
        });

        for (var i = 16384; i < bytes.Length; i += 16384)
        {
            chunks.Writer.TryWrite(bytes.AsMemory(i, Math.Min(16384, bytes.Length - i)));
        }

        chunks.Writer.Complete();
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        RunUntilIdleOnCurrentThread(context.EventLoop);
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        Assert.Equal(Length / content.Length * content.Replace("<p>", "", StringComparison.Ordinal).Length, document.Body!.TextContent!.Length);
        Assert.InRange(allocated, 0, 300_000_000);
    }

    /// <summary>Runs the tasks of the event loop on the current thread until no task is queued and no asynchronous operation is in progress.</summary>
    private static void RunUntilIdleOnCurrentThread(DomEventLoop eventLoop)
    {
        var gate = new object();
        var signaled = false;
        eventLoop.WorkSignal = () =>
        {
            lock (gate)
            {
                signaled = true;
                Monitor.Pulse(gate);
            }
        };

        try
        {
            while (true)
            {
                eventLoop.RunUntilIdle();

                // An operation queues its task before it ends: the operations are checked before the tasks
                if (!eventLoop.HasPendingOperations && !eventLoop.HasPendingWork)
                    return;

                lock (gate)
                {
                    while (!signaled)
                    {
                        Monitor.Wait(gate);
                    }

                    signaled = false;
                }
            }
        }
        finally
        {
            eventLoop.WorkSignal = null;
        }
    }

    [Fact]
    public void Navigate_FiresLoadEvents()
    {
        using var context = new BrowsingContext();
        var document = context.Navigate("https://example.com/", _ => "<p>test</p>");
        Assert.Same(document, context.Document);
        Assert.Equal(DocumentReadyState.Interactive, document.ReadyState);

        var events = new List<string>();
        EventTarget? loadTarget = null;
        document.AddEventListener("DOMContentLoaded", e => events.Add("DOMContentLoaded"));
        document.AddEventListener("readystatechange", e => events.Add("readystatechange:" + document.ReadyState));
        context.Window.AddEventListener("load", e =>
        {
            events.Add("load");
            loadTarget = e.Target;
        });
        context.Window.AddEventListener("pageshow", e => events.Add("pageshow:" + e.Bubbles + ":" + e.Cancelable));
        context.EventLoop.RunUntilIdle();

        // https://html.spec.whatwg.org/multipage/nav-history-apis.html#fire-a-page-transition-event: pageshow bubbles and is cancelable
        Assert.Equal(["DOMContentLoaded", "readystatechange:Complete", "load", "pageshow:True:True"], events);
        Assert.Same(document, loadTarget);
        Assert.Equal(DocumentReadyState.Complete, document.ReadyState);
        Assert.Equal("https://example.com", context.Window.Origin);
        Assert.True(context.Window.IsSecureContext);
    }

    [Fact]
    public void Navigate_TextPlain_TheEncodingOfTheDocumentIsTheCharset()
    {
        using var context = new BrowsingContext();
        var document = context.Navigate("https://example.com/", _ => new DocumentResource(new byte[] { 0x61, 0xA1 }) { Headers = [new("Content-Type", "text/plain;charset=iso-8859-2")] });
        Assert.Equal("ISO-8859-2", document.CharacterSet);
        Assert.Equal("a\U00000104", document.QuerySelector("pre")!.TextContent);
    }

    [Fact]
    public void Navigate_EncodingChange_ReplacesTheDocumentInTheSameWindow()
    {
        // The meta element is after the prescan: the parser restarts with the declared encoding
        using var context = new BrowsingContext();
        var html = "<!DOCTYPE html><!--" + new string('-', 1100) + "--><meta charset=utf-8><p>é</p>";
        var document = context.Navigate("https://example.com/", _ => new DocumentResource(System.Text.Encoding.UTF8.GetBytes(html)));
        context.EventLoop.RunUntilIdle();

        Assert.Equal("UTF-8", document.CharacterSet);
        Assert.Equal("é", document.QuerySelector("p")!.TextContent);
        Assert.Same(document, context.Document);
        Assert.Same(document, context.Window.Document);
        Assert.Equal(1u, context.Window.History.Length);
        Assert.Equal(DocumentReadyState.Complete, document.ReadyState);
    }

    [Fact]
    public void Iframe_InsertedByADomContentLoadedListener_DelaysTheLoadEvent()
    {
        // https://html.spec.whatwg.org/multipage/parsing.html#the-end: the load event is delayed after the DOMContentLoaded event
        using var context = new BrowsingContext();
        var document = context.Navigate("https://example.com/", _ => "<body>");
        var events = new List<string>();
        document.AddEventListener("DOMContentLoaded", _ =>
        {
            var iframe = (HtmlIFrameElement)document.CreateElement("iframe");
            iframe.SetAttribute("srcdoc", "<p>x</p>");
            iframe.AddEventListener("load", _ => events.Add("iframe load:" + iframe.ContentDocument!.Url));
            document.Body!.AppendChild(iframe);
        });
        context.Window.AddEventListener("load", _ => events.Add("load"));
        context.EventLoop.RunUntilIdle();

        Assert.Equal(["iframe load:about:srcdoc", "load"], events);
    }

    [Fact]
    public void Image_InsertedByADomContentLoadedListener_DelaysTheLoadEvent()
    {
        // https://html.spec.whatwg.org/multipage/parsing.html#the-end: the load event is delayed by the images fetched by the
        // DOMContentLoaded listeners
        using var context = new BrowsingContext();
        var document = context.Navigate("https://example.com/", _ => "<body>");
        var events = new List<string>();
        document.AddEventListener("DOMContentLoaded", _ => document.Body!.AppendChild(CreateImage(document, events, stop: null)));
        context.Window.AddEventListener("load", _ => events.Add("load"));
        context.EventLoop.RunUntilIdle();

        Assert.Equal(["image load", "load"], events);
    }

    [Fact]
    public void Stop_BeforeTheLoadEvent_SuppressesTheLoadEvent()
    {
        // As in the browsers, stopping a document whose parsing is finished completes it without the load and pageshow events
        using var context = new BrowsingContext();
        var document = context.Navigate("https://example.com/", _ => "<body>");
        var events = new List<string>();
        document.AddEventListener("DOMContentLoaded", _ => document.Body!.AppendChild(CreateImage(document, events, stop: context.Window)));
        context.Window.AddEventListener("load", _ => events.Add("load"));
        context.Window.AddEventListener("pageshow", _ => events.Add("pageshow"));
        context.EventLoop.RunUntilIdle();

        Assert.Equal(["image load"], events);
        Assert.Equal(DocumentReadyState.Complete, document.ReadyState);
    }

    [Fact]
    public void Stop_WhileAStyleSheetIsLoading_CompletesTheDocumentWithoutTheLoadEvent()
    {
        // As in the browsers, whose stop cancels the fetch of the style sheet: the style sheet no longer delays the completion
        var styleSheet = new TaskCompletionSource<DocumentResource?>();
        var loader = new DelegateDocumentLoader((url, _) => url.EndsWith(".css", StringComparison.Ordinal) ? new ValueTask<DocumentResource?>(styleSheet.Task) : ValueTask.FromResult<DocumentResource?>(new DocumentResource("<link rel=stylesheet href=slow.css>")));
        using var context = new BrowsingContext(new BrowsingContextOptions { DocumentLoader = loader });
        context.Navigate("https://example.com/");
        context.EventLoop.RunUntilIdle();
        var document = context.Document;
        var events = new List<string>();
        document.AddEventListener("readystatechange", _ => events.Add(document.ReadyState.ToString()));
        context.Window.AddEventListener("load", _ => events.Add("load"));
        Assert.Equal(DocumentReadyState.Interactive, document.ReadyState);

        context.Window.Stop();
        context.EventLoop.RunUntilIdle();

        Assert.Equal(DocumentReadyState.Complete, document.ReadyState);
        Assert.Equal(["Complete"], events);
        styleSheet.SetResult(new DocumentResource("p { color: red }"));
        context.EventLoop.RunUntilIdle();
        Assert.Equal(["Complete"], events);
    }

    private static HtmlImageElement CreateImage(Document document, List<string> events, Window? stop)
    {
        var image = (HtmlImageElement)document.CreateElement("img");
        image.AddEventListener("load", _ =>
        {
            events.Add("image load");
            stop?.Stop();
        });
        image.AddEventListener("error", _ => events.Add("image error"));
        image.Src = "data:image/gif;base64,R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7";
        return image;
    }

    [Fact]
    public void Iframe_NavigatedByAFormSubmittedWhileParsing_DelaysTheLoadEvent()
    {
        // https://html.spec.whatwg.org/multipage/parsing.html#the-end: the end spins the event loop until nothing delays the load
        // event, so the planned navigation of a form submitted while the document is parsed delays the load event
        using var engine = TestScriptEngines.CreateDisposable();
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            ScriptEngine = engine,
            DocumentLoader = new DelegateDocumentLoader((_, _) => ValueTask.FromResult<DocumentResource?>(new DocumentResource("<title>Next</title>"))),
        });
        context.Navigate("https://example.com/", _ => """
            <iframe name=target></iframe>
            <form target=target action="javascript:parent.events.push('submit')"></form>
            <script>
              var events = [];
              document.forms[0].submit();
              events.push('after script');
              onload = () => events.push('load');
            </script>
            """);
        context.EventLoop.RunUntilIdle();

        Assert.Equal("after script,submit,load", TestScriptEngines.Evaluate(engine, context.Window, "events.join()"));
    }

    [Fact]
    public void Iframe_CrossOriginFragmentNavigationThroughSrc_FiresTheLoadEvent()
    {
        // As in Chrome and Safari (https://crbug.com/1248444): the container document cannot tell a fragment navigation of a
        // cross-origin document from a navigation to another document
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            DocumentLoader = new DelegateDocumentLoader((_, _) => ValueTask.FromResult<DocumentResource?>(new DocumentResource("<title>Child</title>"))),
        });
        var document = Load(context, "<iframe id=cross src='https://other.example/child.html'></iframe><iframe id=same src='child.html'></iframe>");
        var crossOrigin = (HtmlIFrameElement)document.GetElementById("cross")!;
        var sameOrigin = (HtmlIFrameElement)document.GetElementById("same")!;
        var crossOriginDocument = crossOrigin.ContentDocument;
        var sameOriginDocument = sameOrigin.ContentDocument;
        var events = new List<string>();
        crossOrigin.AddEventListener("load", _ => events.Add("cross"));
        sameOrigin.AddEventListener("load", _ => events.Add("same"));

        crossOrigin.SetAttribute("src", "https://other.example/child.html#foo");
        sameOrigin.SetAttribute("src", "child.html#foo");
        context.EventLoop.RunUntilIdle();

        Assert.Equal(["cross"], events);
        Assert.Same(crossOriginDocument, crossOrigin.ContentDocument);
        Assert.Same(sameOriginDocument, sameOrigin.ContentDocument);
        Assert.Equal("https://example.com/dir/child.html#foo", sameOriginDocument!.Url);
    }

    [Fact]
    public void Iframe_WithoutSrc_FiresLoadEventSynchronously()
    {
        using var context = new BrowsingContext();
        var document = Load(context, "<body>");
        var iframe = (HtmlIFrameElement)document.CreateElement("iframe");
        var loaded = 0;
        iframe.AddEventListener("load", _ => loaded++);
        document.Body!.AppendChild(iframe);

        Assert.Equal(1, loaded);
        var contentDocument = iframe.ContentDocument!;
        Assert.Equal("about:blank", contentDocument.Url);
        Assert.Equal("https://example.com/dir/page.html", contentDocument.BaseUri);
        Assert.Equal("https://example.com", iframe.ContentWindow!.Origin);
        Assert.Same(iframe.ContentWindow, context.Window[0]);
        Assert.Same(context.Window, context.Window.Self);
        Assert.Equal(1u, context.Window.Length);
        Assert.Same(context.Window, iframe.ContentWindow.Parent);
        Assert.Same(context.Window, iframe.ContentWindow.Top);
        Assert.Same(iframe, iframe.ContentWindow.FrameElement);
        Assert.Same(context, iframe.ContentWindow.BrowsingContext!.Parent);
    }

    [Fact]
    public void Iframe_Srcdoc()
    {
        using var context = new BrowsingContext();
        var document = context.Navigate("https://example.com/", _ => "<base href='https://example.com/base/'><iframe name=frame srcdoc='<p>Hello</p>'></iframe>");
        var iframe = (HtmlIFrameElement)document.QuerySelector("iframe")!;
        Assert.Equal("about:blank", iframe.ContentDocument!.Url);

        var events = new List<string>();
        iframe.AddEventListener("load", _ => events.Add("iframe load"));
        context.Window.AddEventListener("load", _ => events.Add("window load"));
        context.EventLoop.RunUntilIdle();

        // The iframe delays the load event of its document
        Assert.Equal(["iframe load", "window load"], events);
        var contentDocument = iframe.ContentDocument!;
        Assert.Equal("about:srcdoc", contentDocument.Url);
        Assert.Equal("Hello", contentDocument.QuerySelector("p")!.TextContent);
        Assert.Equal("CSS1Compat", contentDocument.CompatMode);
        Assert.Equal("https://example.com/base/", contentDocument.BaseUri);
        Assert.Equal(DocumentReadyState.Complete, contentDocument.ReadyState);
        Assert.Same(iframe.ContentWindow, context.Window.GetNamedItem("frame"));
        Assert.Equal("frame", iframe.ContentWindow!.Name);
    }

    [Fact]
    public void NamedProperty_CrossOriginIframe()
    {
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            DocumentLoader = new DelegateDocumentLoader((_, _) => ValueTask.FromResult<DocumentResource?>(new DocumentResource("<title>Child</title>"))),
        });

        Load(context, "<iframe name=a src='https://other.example/'></iframe><iframe id=b name=b src='https://other.example/'></iframe>");
        var iframes = context.Document.QuerySelectorAll("iframe").OfType<HtmlIFrameElement>().ToArray();

        // As in the browsers, the target name of a cross-origin navigable is a supported property name
        Assert.Same(iframes[0].ContentWindow, context.Window.GetNamedItem("a"));
        Assert.Same(iframes[1].ContentWindow, context.Window.GetNamedItem("b"));
    }

    [Fact]
    public void Navigate_CrossOriginDocumentCannotNavigateItsParent()
    {
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            DocumentLoader = new DelegateDocumentLoader((url, _) => ValueTask.FromResult<DocumentResource?>(new DocumentResource(url.Contains("/middle.html", StringComparison.Ordinal) ? "<iframe src='https://other.example/inner.html'></iframe>" : "<p>Inner</p>"))),
        });

        var top = Load(context, "<iframe src='middle.html'></iframe>");
        var middle = ((HtmlIFrameElement)top.QuerySelector("iframe")!).ContentNavigable!;
        var inner = ((HtmlIFrameElement)middle.Document.QuerySelector("iframe")!).ContentNavigable!;
        var url = UrlParser.Parse("https://example.com/dir/other.html", baseUrl: null)!;

        var ex = Assert.Throws<DomException>(() => middle.Navigate(url, inner.Document, NavigationHistoryBehavior.Auto, exceptionsEnabled: true, hasTransientActivation: true));
        Assert.Equal("SecurityError", ex.Name);

        // The cross-origin document can navigate its descendants and itself
        inner.Navigate(url, inner.Document, NavigationHistoryBehavior.Auto, exceptionsEnabled: true);
    }

    [Fact]
    public void Navigate_CrossOriginDocumentNavigatesItsTopOnlyWithTransientActivation()
    {
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            DocumentLoader = new DelegateDocumentLoader((url, _) => ValueTask.FromResult<DocumentResource?>(new DocumentResource(url.Contains("/middle.html", StringComparison.Ordinal) ? "<iframe src='https://other.example/inner.html'></iframe><iframe src='https://example.com/inner.html'></iframe>" : "<p>Inner</p>"))),
        });

        var top = Load(context, "<iframe src='https://other.example/middle.html'></iframe>");
        var middle = ((HtmlIFrameElement)top.QuerySelector("iframe")!).ContentNavigable!;
        var inner = ((HtmlIFrameElement)middle.Document.QuerySelector("iframe")!).ContentNavigable!;
        var url = UrlParser.Parse("https://third.example/", baseUrl: null)!;

        var ex = Assert.Throws<DomException>(() => context.Navigate(url, inner.Document, NavigationHistoryBehavior.Auto, exceptionsEnabled: true, hasTransientActivation: false));
        Assert.Equal("SecurityError", ex.Name);
        ex = Assert.Throws<DomException>(() => context.Navigate(url, middle.Document, NavigationHistoryBehavior.Auto, exceptionsEnabled: true, hasTransientActivation: false));
        Assert.Equal("SecurityError", ex.Name);

        // A document that is same origin with the top-level document can navigate it, even when its parent is cross-origin
        var sameOriginInner = ((HtmlIFrameElement)middle.Document.QuerySelectorAll("iframe")[1]).ContentNavigable!;
        context.Navigate(url, sameOriginInner.Document, NavigationHistoryBehavior.Auto, exceptionsEnabled: true, hasTransientActivation: false);
        context.Navigate(url, middle.Document, NavigationHistoryBehavior.Auto, exceptionsEnabled: true, hasTransientActivation: true);
    }

    [Fact]
    public void WindowOpen_InitialDocumentInheritsTheContentSecurityPolicySandbox()
    {
        using var context = new BrowsingContext();
        context.Navigate("https://example.com/", _ => new DocumentResource("") { Headers = [new("Content-Security-Policy", "sandbox allow-scripts allow-popups allow-popups-to-escape-sandbox")] });
        context.EventLoop.RunUntilIdle();

        // The popup escapes the sandboxing flags of its opener, but its initial about:blank document has the CSP of its opener
        var popup = context.Window.Open("", "_blank")!;
        Assert.True(popup.Document.IsInitialAboutBlank);
        Assert.NotEqual(SandboxingFlags.None, popup.Document.ActiveSandboxingFlags);
        Assert.Equal("null", popup.Document.Origin.Serialize());
    }

    [Theory]
    [InlineData("sandbox", true)]
    [InlineData("sandbox allow-scripts", false)]
    [InlineData("sandbox allow-scripts, sandbox", true)]
    [InlineData("sandbox allow-scripts; sandbox", false)]
    [InlineData("sandbox allow-scripts é", false)]
    [InlineData("sandbox allow-scripts\u000B", false)]
    public void Navigate_ContentSecurityPolicySandbox_UsesTheFirstSandboxDirectiveOfEachPolicy(string header, bool scriptsSandboxed)
    {
        // https://w3c.github.io/webappsec-csp/#parse-serialized-policy: the duplicate directives and the directives that are
        // not ASCII (or contain a control character) are ignored
        using var context = new BrowsingContext();
        context.Navigate("https://example.com/", _ => new DocumentResource("") { Headers = [new("Content-Security-Policy", header)] });
        context.EventLoop.RunUntilIdle();

        Assert.Equal(scriptsSandboxed, (context.Document.ActiveSandboxingFlags & SandboxingFlags.Scripts) != SandboxingFlags.None);
    }

    [Theory]
    [InlineData("https://example.com/", true)]
    [InlineData("http://example.com/", false)]
    public void WindowOpen_InitialDocumentIsASecureContextWhenItsCreatorIs(string url, bool secure)
    {
        using var context = new BrowsingContext();
        context.Navigate(url, _ => new DocumentResource(""));
        context.EventLoop.RunUntilIdle();

        // about:blank is potentially trustworthy, but the initial about:blank document has the top-level creation URL of its creator
        var popup = context.Window.Open("", "_blank")!;
        Assert.True(popup.Document.IsInitialAboutBlank);
        Assert.Equal(secure, popup.IsSecureContext);
    }

    [Fact]
    public void Iframe_Src_UsesDocumentLoader()
    {
        var requests = new List<string>();
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            DocumentLoader = new DelegateDocumentLoader((url, _) =>
            {
                requests.Add(url);
                return ValueTask.FromResult<DocumentResource?>(url.EndsWith(".svg", StringComparison.Ordinal)
                    ? new DocumentResource("<svg xmlns='http://www.w3.org/2000/svg'><rect/></svg>") { Headers = [new("Content-Type", "image/svg+xml")] }
                    : new DocumentResource("<title>Child</title>"));
            }),
        });

        var document = Load(context, "<iframe src='child.html'></iframe><iframe src='image.svg'></iframe>");
        Assert.Equal(["https://example.com/dir/child.html", "https://example.com/dir/image.svg"], requests);

        var iframes = document.QuerySelectorAll("iframe").OfType<HtmlIFrameElement>().ToArray();
        Assert.Equal("Child", iframes[0].ContentDocument!.Title);
        Assert.Equal("https://example.com/dir/child.html", iframes[0].ContentDocument!.Url);
        Assert.Null(iframes[0].GetSvgDocument());

        var svg = iframes[1].GetSvgDocument()!;
        Assert.Equal("image/svg+xml", svg.ContentType);
        Assert.Equal("rect", svg.DocumentElement!.FirstElementChild!.LocalName);
    }

    [Fact]
    public void Embed_Src_DisplaysTheResourceInItsContentNavigable()
    {
        var loader = new DelegateDocumentLoader((_, _) => ValueTask.FromResult<DocumentResource?>(new DocumentResource("<svg xmlns='http://www.w3.org/2000/svg'><rect/></svg>") { Headers = [new("Content-Type", "image/svg+xml")] }));
        using var context = new BrowsingContext(new BrowsingContextOptions { DocumentLoader = loader });
        var events = new List<string>();
        var document = context.Navigate("https://example.com/dir/page.html", _ => "<embed name=e src='image.svg'>");
        var embed = (HtmlEmbedElement)document.QuerySelector("embed")!;
        embed.AddEventListener("load", _ => events.Add("embed load"));
        context.Window.AddEventListener("load", _ => events.Add("window load"));
        context.EventLoop.RunUntilIdle();

        // The resource is fetched once, and the embed element delays the load event of its document
        var request = Assert.Single(loader.Requests);
        Assert.Equal(RequestDestination.Embed, request.Destination);
        Assert.Equal(RequestMode.Navigate, request.Mode);
        Assert.Equal(["embed load", "window load"], events);

        var svg = embed.GetSvgDocument()!;
        Assert.Equal("https://example.com/dir/image.svg", svg.Url);
        Assert.Equal("rect", svg.DocumentElement!.FirstElementChild!.LocalName);
        Assert.Same(svg.DefaultView, context.Window[0]);
        Assert.Same(svg.DefaultView, context.Window.GetNamedItem("e"));
        Assert.Equal("e", svg.DefaultView!.Name);
        Assert.Same(embed, svg.DefaultView.FrameElement);

        // The content navigable is destroyed when the element is removed
        embed.Remove();
        Assert.Null(embed.GetSvgDocument());
        Assert.Equal(0u, context.Window.Length);
    }

    [Fact]
    public void Object_Data_DisplaysADocumentInItsContentNavigable()
    {
        var loader = new DelegateDocumentLoader((_, _) => ValueTask.FromResult<DocumentResource?>(new DocumentResource("<title>Child</title>")));
        using var context = new BrowsingContext(new BrowsingContextOptions { DocumentLoader = loader });
        var events = new List<string>();
        var document = context.Navigate("https://example.com/dir/page.html", _ => "<object name=o data='child.html'><embed src='fallback.html'></object>");
        var obj = (HtmlObjectElement)document.QuerySelector("object")!;
        obj.AddEventListener("load", _ => events.Add("object load"));
        context.Window.AddEventListener("load", _ => events.Add("window load"));
        context.EventLoop.RunUntilIdle();

        // The fallback content (the embed element) is not loaded
        var request = Assert.Single(loader.Requests);
        Assert.Equal("https://example.com/dir/child.html", request.Url);
        Assert.Equal(RequestDestination.Object, request.Destination);
        Assert.Equal(["object load", "window load"], events);
        Assert.Equal("Child", obj.ContentDocument!.Title);
        Assert.Equal("o", obj.ContentWindow!.Name);
        Assert.Same(obj.ContentWindow, context.Window[0]);

        // The name of the content navigable does not change with the attribute
        obj.Name = "other";
        Assert.Equal("o", obj.ContentWindow.Name);
    }

    [Fact]
    public void Object_LoadFailed_FiresErrorAndShowsItsFallbackContent()
    {
        var loader = new DelegateDocumentLoader((url, _) => ValueTask.FromResult<DocumentResource?>(url.EndsWith("missing.html", StringComparison.Ordinal)
            ? new DocumentResource("Not found") { StatusCode = 404 }
            : new DocumentResource("<title>Fallback</title>")));
        using var context = new BrowsingContext(new BrowsingContextOptions { DocumentLoader = loader });
        var events = new List<string>();
        var document = context.Navigate("https://example.com/dir/page.html", _ => "<object data='missing.html'><embed src='fallback.html'></object>");
        var obj = (HtmlObjectElement)document.QuerySelector("object")!;
        obj.AddEventListener("error", _ => events.Add("object error"));
        obj.AddEventListener("load", _ => events.Add("object load"));
        context.Window.AddEventListener("load", _ => events.Add("window load"));
        context.EventLoop.RunUntilIdle();

        Assert.Equal(["object error", "window load"], events);
        Assert.Null(obj.ContentWindow);

        // The embed element of the fallback content is loaded, before the load event of the document
        Assert.Equal(["https://example.com/dir/missing.html", "https://example.com/dir/fallback.html"], loader.Requests.Select(r => r.Url));
        Assert.Equal("Fallback", context.Window[0]!.Document.Title);
    }

    [Fact]
    public void Object_Image_FiresLoadWithoutContentNavigable()
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52, 0, 0, 0, 1, 0, 0, 0, 1];
        var loader = new DelegateDocumentLoader((url, _) => ValueTask.FromResult<DocumentResource?>(url.Contains(".png", StringComparison.Ordinal)
            ? new DocumentResource(png) { Headers = [new("Content-Type", "image/png")] }
            : new DocumentResource("x") { Headers = [new("Content-Type", "application/x-unknown")] }));
        using var context = new BrowsingContext(new BrowsingContextOptions { DocumentLoader = loader });
        var document = Load(context, "<object id=image data='image.png'></object><object id=unknown data='file.bin'></object>");
        var image = (HtmlObjectElement)document.GetElementById("image")!;
        var unknown = (HtmlObjectElement)document.GetElementById("unknown")!;
        var events = new List<string>();
        image.AddEventListener("load", _ => events.Add("image load"));
        unknown.AddEventListener("load", _ => events.Add("unknown load"));
        unknown.AddEventListener("error", _ => events.Add("unknown error"));
        image.Data = "image.png?2";
        unknown.Data = "file.bin?2";
        context.EventLoop.RunUntilIdle();

        // An unsupported type shows the fallback content, without an event
        Assert.Equal(["image load"], events);
        Assert.Null(image.ContentWindow);
        Assert.Null(unknown.ContentWindow);
        Assert.Equal(0u, context.Window.Length);
    }

    [Fact]
    public async Task Iframe_Src_AsynchronousDocumentLoader()
    {
        var loaderRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            DocumentLoader = new DelegateDocumentLoader(async (url, cancellationToken) =>
            {
                await loaderRelease.Task.WaitAsync(cancellationToken);
                return new DocumentResource("<title>" + url + "</title>");
            }),
        });

        var eventLoop = context.EventLoop;
        var document = context.Navigate("https://example.com/", _ => "<iframe src='child.html'></iframe>");
        var events = new List<string>();
        var iframe = (HtmlIFrameElement)document.QuerySelector("iframe")!;
        iframe.AddEventListener("load", _ => events.Add("iframe load"));
        context.Window.AddEventListener("load", _ => events.Add("window load"));

        // The load event of the document waits for the document of the iframe
        eventLoop.RunUntilIdle();
        Assert.True(eventLoop.HasPendingOperations);
        Assert.Equal(DocumentReadyState.Interactive, document.ReadyState);
        Assert.Empty(events);

        loaderRelease.SetResult();
        await eventLoop.RunUntilIdleAsync(TestContext.Current.CancellationToken);
        Assert.False(eventLoop.HasPendingOperations);
        Assert.Equal(["iframe load", "window load"], events);
        Assert.Equal("https://example.com/child.html", iframe.ContentDocument!.Title);
        Assert.Equal(DocumentReadyState.Complete, document.ReadyState);
    }

    [Fact]
    public async Task Iframe_Removal_CancelsTheDocumentLoader()
    {
        var canceled = new TaskCompletionSource();
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            DocumentLoader = new DelegateDocumentLoader(async (url, cancellationToken) =>
            {
                cancellationToken.Register(() => canceled.TrySetResult());
                await Task.Delay(Timeout.Infinite, cancellationToken);
                return null;
            }),
        });

        var eventLoop = context.EventLoop;
        var document = context.Navigate("https://example.com/", _ => "<iframe src='child.html'></iframe>");
        eventLoop.RunUntilIdle();
        Assert.True(eventLoop.HasPendingOperations);

        // The removed iframe no longer delays the load event
        document.QuerySelector("iframe")!.Remove();
        await canceled.Task.WaitAsync(TestContext.Current.CancellationToken);
        await eventLoop.RunUntilIdleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(DocumentReadyState.Complete, document.ReadyState);
    }

    [Fact]
    public void Iframe_Src_WithoutDocumentLoader_IsANetworkError()
    {
        using var context = new BrowsingContext();
        var document = Load(context, "<iframe src='https://other.example/'></iframe>");
        var iframe = (HtmlIFrameElement)document.QuerySelector("iframe")!;

        // The error document has an opaque origin
        Assert.NotNull(iframe.ContentWindow);
        Assert.Null(iframe.ContentDocument);
        Assert.Equal(DocumentReadyState.Complete, document.ReadyState);
    }

    [Fact]
    public void Iframe_NavigationToTheUrlOfTwoAncestors_IsBlocked()
    {
        var requests = new List<string>();
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            DocumentLoader = new DelegateDocumentLoader((url, _) =>
            {
                requests.Add(url);
                return ValueTask.FromResult<DocumentResource?>(new DocumentResource("<iframe></iframe>"));
            }),
        });

        var document = Load(context, "<iframe></iframe>");

        // As in the browsers, one level of self-reference is allowed
        var iframe = (HtmlIFrameElement)document.QuerySelector("iframe")!;
        iframe.ContentWindow!.Location.Href = "https://example.com/dir/page.html#child";
        context.EventLoop.RunUntilIdle();
        Assert.Equal("https://example.com/dir/page.html#child", iframe.ContentDocument!.Url);

        // The next level is not loaded, whatever the fragment
        var nestedIframe = (HtmlIFrameElement)iframe.ContentDocument.QuerySelector("iframe")!;
        nestedIframe.ContentWindow!.Location.Href = "https://example.com/dir/page.html#nested";
        context.EventLoop.RunUntilIdle();
        Assert.Equal("about:blank", nestedIframe.ContentDocument!.Url);
        Assert.Equal(["https://example.com/dir/page.html#child"], requests);

        // Another URL is loaded
        nestedIframe.ContentWindow!.Location.Href = "https://example.com/dir/page.html?nested";
        context.EventLoop.RunUntilIdle();
        Assert.Equal("https://example.com/dir/page.html?nested", nestedIframe.ContentDocument!.Url);
    }

    [Fact]
    public void Iframe_SrcOfTwoAncestors_IsNotLoaded()
    {
        var requests = new List<string>();
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            DocumentLoader = new DelegateDocumentLoader((url, _) =>
            {
                requests.Add(url);
                return ValueTask.FromResult<DocumentResource?>(new DocumentResource("<iframe src='page.html#nested'></iframe>"));
            }),
        });

        // As in the browsers (the specification blocks any self-reference), one level of self-reference is allowed and the
        // next level is not loaded, whatever the fragment
        var document = Load(context, "<iframe src='page.html#child'></iframe>");
        var iframe = (HtmlIFrameElement)document.QuerySelector("iframe")!;
        Assert.Equal("https://example.com/dir/page.html#child", iframe.ContentDocument!.Url);

        var nestedIframe = (HtmlIFrameElement)iframe.ContentDocument.QuerySelector("iframe")!;
        Assert.Equal("about:blank", nestedIframe.ContentDocument!.Url);
        Assert.Equal(["https://example.com/dir/page.html#child"], requests);
    }

    [Fact]
    public void Iframe_NestedInInitialAboutBlankDocuments_DepthIsLimited()
    {
        using var context = new BrowsingContext();
        var document = Load(context, "<p>root</p>");

        // Each iframe is inserted in the initial about:blank document of the previous one: as in the browsers, the frames
        // nested too deeply have no content navigable
        var depth = 0;
        HtmlIFrameElement iframe;
        while (true)
        {
            iframe = (HtmlIFrameElement)document.CreateElement("iframe");
            document.DocumentElement!.AppendChild(iframe);
            if (iframe.ContentDocument is not { } childDocument || depth >= 500)
                break;

            document = childDocument;
            depth++;
        }

        Assert.Equal(20, depth);
        Assert.Null(iframe.ContentWindow);
        context.EventLoop.RunUntilIdle();
        Assert.True(document.IsFullyActive);
    }

    [Fact]
    public void Iframe_NumberOfNavigablesOfAPageIsLimited()
    {
        using var context = new BrowsingContext();
        var document = Load(context, "<p>root</p>");

        // As in Chrome, a page has at most 1000 frames: the frames of the nested documents count too
        var outer = (HtmlIFrameElement)document.CreateElement("iframe");
        document.DocumentElement!.AppendChild(outer);
        var nestedDocument = outer.ContentDocument!;
        var iframes = new List<HtmlIFrameElement>();
        for (var i = 0; i < BrowsingContext.MaxDescendantNavigables + 10; i++)
        {
            var iframe = (HtmlIFrameElement)(i % 2 == 0 ? document : nestedDocument).CreateElement("iframe");
            (i % 2 == 0 ? document : nestedDocument).DocumentElement!.AppendChild(iframe);
            iframes.Add(iframe);
        }

        Assert.Equal(BrowsingContext.MaxDescendantNavigables - 1, iframes.Count(iframe => iframe.ContentWindow is not null));
        Assert.Null(iframes[^1].ContentWindow);

        // Removing a frame makes room for another one
        iframes[0].Remove();
        var last = (HtmlIFrameElement)document.CreateElement("iframe");
        document.DocumentElement.AppendChild(last);
        Assert.NotNull(last.ContentWindow);
    }

    [Fact]
    public void Iframe_Removal_DestroysTheBrowsingContext()
    {
        using var context = new BrowsingContext();
        var document = Load(context, "<iframe></iframe>");
        var iframe = (HtmlIFrameElement)document.QuerySelector("iframe")!;
        var window = iframe.ContentWindow!;
        var childDocument = iframe.ContentDocument!;

        iframe.Remove();
        Assert.Null(iframe.ContentWindow);
        Assert.Null(iframe.ContentDocument);
        Assert.True(window.Closed);
        Assert.Null(window.Parent);
        Assert.Null(childDocument.DefaultView);
        Assert.Equal(0u, context.Window.Length);
        Assert.Empty(context.Children);

        // A new browsing context is created when the iframe is inserted again
        document.Body!.AppendChild(iframe);
        Assert.NotNull(iframe.ContentWindow);
        Assert.NotSame(window, iframe.ContentWindow);
    }

    [Fact]
    public void Location_HashNavigation()
    {
        using var context = new BrowsingContext();
        var document = Load(context, "<div id=a></div><div id=b></div>");
        var window = context.Window;
        var events = new List<string>();
        window.AddEventListener("popstate", e => events.Add("popstate"));
        window.AddEventListener("hashchange", e => events.Add("hashchange " + ((HashChangeEvent)e).OldUrl + " " + ((HashChangeEvent)e).NewUrl));

        Assert.Null(document.QuerySelector(":target"));
        window.Location.Hash = "b";
        Assert.Equal("https://example.com/dir/page.html#b", document.Url);
        Assert.Equal("#b", window.Location.Hash);
        Assert.Equal("b", document.QuerySelector(":target")!.Id);
        Assert.Equal(["popstate"], events);

        context.EventLoop.RunUntilIdle();
        Assert.Equal(["popstate", "hashchange https://example.com/dir/page.html https://example.com/dir/page.html#b"], events);
        Assert.Equal(2u, window.History.Length);

        // Setting the same fragment does not navigate
        window.Location.Hash = "#b";
        Assert.Equal(2u, window.History.Length);

        window.History.Back();
        context.EventLoop.RunUntilIdle();
        Assert.Equal("https://example.com/dir/page.html", document.Url);
        Assert.Null(document.QuerySelector(":target"));
    }

    // The element indicated by the fragment is found once: the tree is not walked again for each matched element
    [Fact(DisableParallelization = true)]
    public void Target_FragmentThatIndicatesNoElement_MatchedInLinearTime()
    {
        using var context = new BrowsingContext();
        var html = string.Concat(Enumerable.Repeat("<p></p>", 100_000)) + "<a name=last></a>";
        var (document, targets) = CpuTimeBudget.Run("Matching :target with a fragment that indicates no element", TimeSpan.FromSeconds(30), () =>
        {
            var loaded = Load(context, html, "https://example.com/dir/page.html#missing");
            return (loaded, loaded.QuerySelectorAll(":target, :target-within"));
        });
        Assert.Empty(targets);

        // The cached element follows the changes of the tree and of the fragment
        context.Window.Location.Hash = "last";
        Assert.Equal("a", document.QuerySelector(":target")!.LocalName);
        document.QuerySelector("a")!.SetAttribute("name", "other");
        Assert.Null(document.QuerySelector(":target"));
        document.Body!.FirstElementChild!.Id = "last";
        Assert.Same(document.Body.FirstElementChild, document.QuerySelector(":target"));
    }

    [Fact]
    public void Location_HashNavigation_InvalidatesTargetStyles()
    {
        using var context = new BrowsingContext();
        var document = Load(context, "<style>div:target { z-index: 1 }</style><div id=a></div><div id=b></div>");
        var window = context.Window;
        var a = document.GetElementById("a")!;
        var b = document.GetElementById("b")!;
        Assert.Equal("auto", window.GetComputedStyle(a).ZIndex);
        Assert.Equal("auto", window.GetComputedStyle(b).ZIndex);

        window.Location.Hash = "a";
        Assert.Equal("1", window.GetComputedStyle(a).ZIndex);
        Assert.Equal("auto", window.GetComputedStyle(b).ZIndex);

        window.Location.Hash = "b";
        Assert.Equal("auto", window.GetComputedStyle(a).ZIndex);
        Assert.Equal("1", window.GetComputedStyle(b).ZIndex);

        window.Location.Hash = "missing";
        Assert.Equal("auto", window.GetComputedStyle(a).ZIndex);
        Assert.Equal("auto", window.GetComputedStyle(b).ZIndex);
    }

    [Fact]
    public void History_PushStateAndReplaceState()
    {
        using var context = new BrowsingContext();
        var document = Load(context, "");
        var history = context.Window.History;
        Assert.Equal(1u, history.Length);
        Assert.Null(history.State);
        Assert.Equal(ScrollRestoration.Auto, history.ScrollRestoration);

        history.PushState("state", "", "other.html?query");
        Assert.Equal("https://example.com/dir/other.html?query", document.Url);
        Assert.Equal("state", history.State);
        Assert.Equal(2u, history.Length);

        // The state is structured-serialized: an object that is not serializable throws before the URL is updated
        var cloneError = Assert.Throws<DomException>(() => history.PushState(new object(), "", "third.html"));
        Assert.Equal("DataCloneError", cloneError.Name);
        Assert.Equal("https://example.com/dir/other.html?query", document.Url);

        history.ReplaceState("replaced", "");
        Assert.Equal("replaced", history.State);
        Assert.Equal(2u, history.Length);

        var ex = Assert.Throws<DomException>(() => history.PushState(null, "", "https://other.example/"));
        Assert.Equal("SecurityError", ex.Name);

        object? popState = "not fired";
        context.Window.AddEventListener("popstate", e => popState = ((PopStateEvent)e).State);
        history.Go(-1);
        context.EventLoop.RunUntilIdle();
        Assert.Null(popState);
        Assert.Equal("https://example.com/dir/page.html", document.Url);

        history.Forward();
        context.EventLoop.RunUntilIdle();
        Assert.Equal("replaced", popState);
    }

    [Fact]
    public void DocumentLoader_ReceivesTheCookieJar()
    {
        var cookies = new CookieJar();
        var loader = new DelegateDocumentLoader((url, _) => ValueTask.FromResult<DocumentResource?>(new DocumentResource("")));
        using var context = new BrowsingContext(new BrowsingContextOptions { DocumentLoader = loader, CookieJar = cookies });
        Load(context, "<iframe src='child.html'></iframe>");

        Assert.Equal("https://example.com/dir/child.html", loader.LastRequest!.Url);
        Assert.Same(cookies, loader.LastRequest.CookieJar);
        Assert.Equal("https://example.com", loader.LastRequest.SiteForCookies);
        Assert.Equal("https://example.com", loader.LastRequest.TopLevelOrigin);
    }

    [Fact]
    public void DocumentLoader_ReceivesTheOriginOfTheInitiator()
    {
        var loader = new DelegateDocumentLoader((url, _) => ValueTask.FromResult<DocumentResource?>(new DocumentResource("")));
        using var context = new BrowsingContext(new BrowsingContextOptions { DocumentLoader = loader });
        Load(context, "<iframe src='https://other.example.com/child.html'></iframe>");
        Assert.Equal("https://other.example.com/child.html", loader.LastRequest!.Url);
        Assert.Equal("https://example.com", loader.LastRequest.Origin);

        // The application navigates: no initiator
        context.Navigate("next.html");
        context.EventLoop.RunUntilIdle();
        Assert.Equal("https://example.com/dir/next.html", loader.LastRequest.Url);
        Assert.Null(loader.LastRequest.Origin);
    }

    [Fact]
    public void Location_CrossDocumentNavigation()
    {
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            DocumentLoader = new DelegateDocumentLoader((url, _) => ValueTask.FromResult<DocumentResource?>(new DocumentResource("<title>" + url + "</title>"))),
        });

        var document = Load(context, "");
        context.Window.Location.Assign("next.html");
        Assert.Same(document, context.Document);

        context.EventLoop.RunUntilIdle();
        Assert.NotSame(document, context.Document);
        Assert.Equal("https://example.com/dir/next.html", context.Document.Title);
        Assert.Equal(2u, context.Window.History.Length);
        Assert.True(document.IsInBackForwardCache);

        context.Navigate("https://example.com/final.html");
        context.EventLoop.RunUntilIdle();
        Assert.Equal("https://example.com/final.html", context.Document.Url);
    }

    [Fact]
    public void History_Traversal_RestoresFormControlState()
    {
        // The document is loaded again by the traversal: it is not kept in the back/forward cache
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            BackForwardCacheSize = 0,
            DocumentLoader = new DelegateDocumentLoader((url, _) => ValueTask.FromResult<DocumentResource?>(new DocumentResource(url.EndsWith("page.html", StringComparison.Ordinal)
                ? "<form><input id=text><input id=off autocomplete=off><input id=password type=password><input id=check type=checkbox><textarea id=area></textarea><select id=select><option>a<option>b</select><select id=multiple multiple><option>x<option>y<option>z</select></form><form autocomplete=off><input id=formoff></form>"
                : "<title>next</title>"))),
        });

        context.Navigate("https://example.com/dir/page.html");
        context.EventLoop.RunUntilIdle();
        void SetValues()
        {
            var document = context.Document;
            ((HtmlInputElement)document.GetElementById("text")!).Value = "text";
            ((HtmlInputElement)document.GetElementById("off")!).Value = "off";
            ((HtmlInputElement)document.GetElementById("password")!).Value = "password";
            ((HtmlInputElement)document.GetElementById("check")!).Checked = true;
            ((HtmlTextAreaElement)document.GetElementById("area")!).Value = "area";
            ((HtmlSelectElement)document.GetElementById("select")!).Value = "b";
            var multiple = (HtmlSelectElement)document.GetElementById("multiple")!;
            multiple.Options[1]!.Selected = true;
            multiple.Options[2]!.Selected = true;
            ((HtmlInputElement)document.GetElementById("formoff")!).Value = "formoff";
        }

        SetValues();
        context.Window.Location.Assign("next.html");
        context.EventLoop.RunUntilIdle();
        Assert.Equal("next", context.Document.Title);

        context.Window.History.Back();
        context.EventLoop.RunUntilIdle();
        var restored = context.Document;
        Assert.Equal("text", ((HtmlInputElement)restored.GetElementById("text")!).Value);
        Assert.Equal("", ((HtmlInputElement)restored.GetElementById("off")!).Value);
        Assert.Equal("", ((HtmlInputElement)restored.GetElementById("password")!).Value);
        Assert.True(((HtmlInputElement)restored.GetElementById("check")!).Checked);
        Assert.Equal("area", ((HtmlTextAreaElement)restored.GetElementById("area")!).Value);
        Assert.Equal("b", ((HtmlSelectElement)restored.GetElementById("select")!).Value);
        Assert.Equal(["y", "z"], ((HtmlSelectElement)restored.GetElementById("multiple")!).SelectedOptions.OfType<HtmlOptionElement>().Select(option => option.Value));
        Assert.Equal("", ((HtmlInputElement)restored.GetElementById("formoff")!).Value);

        // A reload does not restore the state of the form controls
        SetValues();
        context.Window.Location.Reload();
        context.EventLoop.RunUntilIdle();
        Assert.NotSame(restored, context.Document);
        Assert.Equal("", ((HtmlInputElement)context.Document.GetElementById("text")!).Value);
        Assert.Equal("a", ((HtmlSelectElement)context.Document.GetElementById("select")!).Value);
    }

    [Fact]
    public void History_Traversal_BackForwardCacheResetsTheAutocompleteOffControls()
    {
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            DocumentLoader = new DelegateDocumentLoader((url, _) => ValueTask.FromResult<DocumentResource?>(new DocumentResource(url.EndsWith("page.html", StringComparison.Ordinal)
                ? "<form><input id=text><input id=off autocomplete=off value=initial></form><form autocomplete=off><input id=formoff></form>"
                : "<title>next</title>"))),
        });

        context.Navigate("https://example.com/dir/page.html");
        context.EventLoop.RunUntilIdle();
        var document = context.Document;
        ((HtmlInputElement)document.GetElementById("text")!).Value = "text";
        ((HtmlInputElement)document.GetElementById("off")!).Value = "off";
        ((HtmlInputElement)document.GetElementById("formoff")!).Value = "formoff";
        context.Window.Location.Assign("next.html");
        context.EventLoop.RunUntilIdle();
        Assert.Equal("next", context.Document.Title);

        context.Window.History.Back();
        context.EventLoop.RunUntilIdle();

        // https://html.spec.whatwg.org/multipage/browsing-the-web.html#reactivate-a-document: the document is restored from the
        // back/forward cache, and its controls whose autofill field name is "off" are reset
        Assert.Same(document, context.Document);
        Assert.Equal("text", ((HtmlInputElement)document.GetElementById("text")!).Value);
        Assert.Equal("initial", ((HtmlInputElement)document.GetElementById("off")!).Value);
        Assert.Equal("", ((HtmlInputElement)document.GetElementById("formoff")!).Value);
    }

    [Fact]
    public void History_Traversal_RestoresTheEntriesOfTheChildNavigables()
    {
        var requests = new List<string>();
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            // The document is loaded again by the traversal: it is not kept in the back/forward cache
            BackForwardCacheSize = 0,
            DocumentLoader = new DelegateDocumentLoader((url, _) =>
            {
                requests.Add(url);
                return ValueTask.FromResult<DocumentResource?>(new DocumentResource(url.EndsWith("page.html", StringComparison.Ordinal) ? "<iframe src='child.html'></iframe>" : "<title>" + url + "</title>"));
            }),
        });

        context.Navigate("https://example.com/dir/page.html");
        context.EventLoop.RunUntilIdle();
        var iframe = (HtmlIFrameElement)context.Document.QuerySelector("iframe")!;
        iframe.ContentWindow!.Location.Assign("other.html");
        context.EventLoop.RunUntilIdle();
        Assert.Equal("https://example.com/dir/other.html", iframe.ContentDocument!.Url);
        Assert.Equal(2u, context.Window.History.Length);

        context.Window.Location.Assign("next.html");
        context.EventLoop.RunUntilIdle();
        Assert.Equal(3u, context.Window.History.Length);

        // The iframe of the document loaded again restores the entry it had navigated to, instead of loading its src
        requests.Clear();
        context.Window.History.Back();
        context.EventLoop.RunUntilIdle();
        iframe = (HtmlIFrameElement)context.Document.QuerySelector("iframe")!;
        Assert.Equal("https://example.com/dir/other.html", iframe.ContentDocument!.Url);
        Assert.Equal(["https://example.com/dir/page.html", "https://example.com/dir/other.html"], requests);
        Assert.Equal(3u, context.Window.History.Length);

        // The iframe keeps its session history
        var document = context.Document;
        context.Window.History.Back();
        context.EventLoop.RunUntilIdle();
        Assert.Same(document, context.Document);
        Assert.Same(iframe, context.Document.QuerySelector("iframe"));
        Assert.Equal("https://example.com/dir/child.html", iframe.ContentDocument!.Url);

        // A reload loads the src of the iframe
        context.Window.History.Forward();
        context.EventLoop.RunUntilIdle();
        Assert.Equal("https://example.com/dir/other.html", iframe.ContentDocument!.Url);
        context.Window.Location.Reload();
        context.EventLoop.RunUntilIdle();
        iframe = (HtmlIFrameElement)context.Document.QuerySelector("iframe")!;
        Assert.Equal("https://example.com/dir/child.html", iframe.ContentDocument!.Url);
        Assert.Equal(3u, context.Window.History.Length);
    }

    [Fact]
    public void Hyperlink_Click_NavigatesTheTargetNavigable()
    {
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            DocumentLoader = new DelegateDocumentLoader((url, _) => ValueTask.FromResult<DocumentResource?>(new DocumentResource("<title>" + url + "</title>"))),
        });

        var document = Load(context, "<iframe name=frame></iframe><a id=self href='next.html'>x</a><a id=frame href='frame.html' target=frame>x</a><a id=blank href='blank.html' target=_blank>x</a><a id=download href='file.txt' download>x</a>");
        var frame = context.Children[0];

        // _blank needs an auxiliary browsing context (not supported), and the downloads are not followed
        ((HtmlElement)document.GetElementById("blank")!).Click();
        ((HtmlElement)document.GetElementById("download")!).Click();
        context.EventLoop.RunUntilIdle();
        Assert.Same(document, context.Document);

        ((HtmlElement)document.GetElementById("frame")!).Click();
        context.EventLoop.RunUntilIdle();
        Assert.Same(document, context.Document);
        Assert.Equal("https://example.com/dir/frame.html", frame.Document.Title);

        ((HtmlElement)document.GetElementById("self")!).Click();
        context.EventLoop.RunUntilIdle();
        Assert.Equal("https://example.com/dir/next.html", context.Document.Title);
    }

    [Fact]
    public void Download_HyperlinkAndAttachmentAreHandedToTheApplication()
    {
        var downloads = new List<string>();
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            DocumentLoader = new DelegateDocumentLoader((url, _) => ValueTask.FromResult<DocumentResource?>(url.Contains("attachment", StringComparison.Ordinal)
                ? new DocumentResource("content") { Headers = [new("Content-Disposition", "attachment; filename=a.txt")] }
                : new DocumentResource("<title>" + url + "</title>"))),
            DownloadStarted = (_, download) => downloads.Add(download.Url + " " + (download.Filename ?? "(navigation)") + " " + download.Resource.Content),
        });

        var document = Load(context, "<a id=download href='file.txt' download=name.txt>x</a><a id=attachment href='attachment.txt'>x</a><iframe sandbox=allow-same-origin srcdoc='<a href=file.txt download>x</a>'></iframe>");
        ((HtmlElement)document.GetElementById("download")!).Click();
        ((HtmlElement)document.GetElementById("attachment")!).Click();
        context.EventLoop.RunUntilIdle();
        Assert.Same(document, context.Document);
        Assert.Equal(["https://example.com/dir/file.txt name.txt <title>https://example.com/dir/file.txt</title>", "https://example.com/dir/attachment.txt (navigation) content"], downloads);

        // The documents sandboxed without allow-downloads do not download
        downloads.Clear();
        ((HtmlElement)context.Children[0].Document.QuerySelector("a")!).Click();
        context.EventLoop.RunUntilIdle();
        Assert.Empty(downloads);
    }

    [Fact]
    public void Hyperlink_Click_EditableLinkDoesNotNavigate()
    {
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            DocumentLoader = new DelegateDocumentLoader((url, _) => ValueTask.FromResult<DocumentResource?>(new DocumentResource("<title>" + url + "</title>"))),
        });

        var document = Load(context, "<a href='next.html' contenteditable>x</a>");
        ((HtmlElement)document.QuerySelector("a")!).Click();
        context.EventLoop.RunUntilIdle();
        Assert.Same(document, context.Document);
    }

    [Fact]
    public void Hyperlink_Click_SendsPings()
    {
        var loader = new DelegateDocumentLoader((url, _) => ValueTask.FromResult<DocumentResource?>(new DocumentResource("<title>" + url + "</title>")));
        using var context = new BrowsingContext(new BrowsingContextOptions { DocumentLoader = loader });

        // The ping URLs are encoding-parsed relative to the document; the URLs that are not HTTP(S) URLs are ignored
        var html = "<iframe name=frame></iframe><a href='next.html' target=frame ping='ping.py?q=\u00FF ftp://example.com/ping https://other.example/ping'>x</a>";
        var document = context.Navigate("https://example.com/dir/page.html", _ => new DocumentResource(System.Text.Encoding.Latin1.GetBytes(html)) { Headers = [new("Content-Type", "text/html; charset=windows-1252")] });
        context.EventLoop.RunUntilIdle();

        ((HtmlElement)document.QuerySelector("a")!).Click();
        context.EventLoop.RunUntilIdle();

        var pings = loader.Requests.Where(request => request.Destination == RequestDestination.Ping).ToList();
        Assert.Equal(["https://example.com/dir/ping.py?q=%FF", "https://other.example/ping"], pings.Select(request => request.Url));
        Assert.All(pings, request =>
        {
            Assert.Equal("POST", request.Method);
            Assert.Equal("PING"u8.ToArray(), request.Body!.Value.ToArray());
            Assert.Equal("text/ping", request.BodyContentType);
            Assert.Null(request.Referrer);
        });

        // The document is https: so the cross-origin ping has no Ping-From header
        Assert.Equal([new("Origin", "https://example.com"), new("Ping-From", "https://example.com/dir/page.html"), new("Ping-To", "https://example.com/dir/next.html")], GetPingHeaders(pings[0]));
        Assert.Equal([new("Origin", "https://example.com"), new("Ping-To", "https://example.com/dir/next.html")], GetPingHeaders(pings[1]));
        Assert.All(pings, request => Assert.Contains(new KeyValuePair<string, string>("Content-Type", "text/ping"), request.Headers));
        Assert.Equal("https://example.com/dir/next.html", context.Children[0].Document.Title);
    }

    private static List<KeyValuePair<string, string>> GetPingHeaders(DocumentRequest request)
        => [.. request.Headers.Where(header => header.Key is "Origin" or "Ping-From" or "Ping-To").OrderBy(header => header.Key, StringComparer.Ordinal)];

    [Fact]
    public void MathMLHyperlink_Click_NavigatesAndSendsPings()
    {
        var loader = new DelegateDocumentLoader((url, _) => ValueTask.FromResult<DocumentResource?>(new DocumentResource("<title>" + url + "</title>")));
        using var context = new BrowsingContext(new BrowsingContextOptions { DocumentLoader = loader });
        var document = Load(context, "<math><a href='next.html' ping='ping.py'><mi>x</mi></a></math>");

        // https://w3c.github.io/mathml-core/#the-a-element: the attributes have the same semantics as for the HTML a element
        var link = Assert.IsType<MathMLAnchorElement>(document.QuerySelector("a"));
        Assert.Equal(0, link.TabIndex);
        Assert.True(link.Matches(":any-link"));
        link.QuerySelector("mi")!.DispatchEvent(new MouseEvent("click", new MouseEventInit { Bubbles = true, Cancelable = true }));
        context.EventLoop.RunUntilIdle();

        Assert.Equal(["https://example.com/dir/ping.py"], loader.Requests.Where(request => request.Destination == RequestDestination.Ping).Select(request => request.Url));
        Assert.Equal("https://example.com/dir/next.html", context.Document.Title);
    }

    [Fact]
    public void MathMLHyperlink_RelAndReferrerPolicy()
    {
#pragma warning disable WEBPLATEXP0032 // The attributes are not specified yet
        using var context = new BrowsingContext();
        var document = Load(context, "<math><a href='next.html' rel='noopener help' referrerpolicy=ORIGIN><mi>x</mi></a></math>");
        var link = Assert.IsType<MathMLAnchorElement>(document.QuerySelector("a"));
        Assert.Equal("noopener help", link.Rel);
        Assert.Equal(["noopener", "help"], link.RelList);
        Assert.True(link.RelList.Supports("noreferrer"));
        Assert.Equal("origin", link.ReferrerPolicy);

        link.RelList.Add("noreferrer");
        link.ReferrerPolicy = "unknown";
        Assert.Equal("noopener help noreferrer", link.GetAttribute("rel"));
        Assert.Equal("unknown", link.GetAttribute("referrerpolicy"));
        Assert.Equal("", link.ReferrerPolicy);
#pragma warning restore WEBPLATEXP0032
    }

    [Fact]
    public void SvgHyperlink_Click_NavigatesAndSendsPings()
    {
        var loader = new DelegateDocumentLoader((url, _) => ValueTask.FromResult<DocumentResource?>(new DocumentResource("<title>" + url + "</title>")));
        using var context = new BrowsingContext(new BrowsingContextOptions { DocumentLoader = loader });
        var document = Load(context, "<svg><a href='next.html' ping='ping.py other.py'><rect width=10 height=10 /></a></svg>");

        // https://svgwg.org/svg2-draft/linking.html#AElementPingAttribute: the ping attribute has the semantics of the HTML one
        var link = Assert.IsType<SvgAElement>(document.QuerySelector("a"));
        link.QuerySelector("rect")!.DispatchEvent(new MouseEvent("click", new MouseEventInit { Bubbles = true, Cancelable = true }));
        context.EventLoop.RunUntilIdle();

        Assert.Equal(["https://example.com/dir/ping.py", "https://example.com/dir/other.py"], loader.Requests.Where(request => request.Destination == RequestDestination.Ping).Select(request => request.Url));
        Assert.Equal("https://example.com/dir/next.html", context.Document.Title);
    }

    [Fact]
    public void Hyperlink_UsesTheTargetOfTheBaseElement()
    {
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            DocumentLoader = new DelegateDocumentLoader((url, _) => ValueTask.FromResult<DocumentResource?>(new DocumentResource("<title>" + url + "</title>"))),
        });

        var document = Load(context, "<base target=frame><iframe name=frame></iframe><a href='frame.html'>x</a>");
        ((HtmlElement)document.QuerySelector("a")!).Click();
        context.EventLoop.RunUntilIdle();
        Assert.Same(document, context.Document);
        Assert.Equal("https://example.com/dir/frame.html", context.Children[0].Document.Title);
    }

    [Fact]
    public void Hyperlink_EmptyTargetUsesTheTargetOfTheBaseElement()
    {
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            DocumentLoader = new DelegateDocumentLoader((url, _) => ValueTask.FromResult<DocumentResource?>(new DocumentResource("<title>" + url + "</title>"))),
        });

        var document = Load(context, "<base target=frame><iframe name=frame></iframe><a href='frame.html' target=''>x</a>");
        ((HtmlElement)document.QuerySelector("a")!).Click();
        context.EventLoop.RunUntilIdle();
        Assert.Same(document, context.Document);
        Assert.Equal("https://example.com/dir/frame.html", context.Children[0].Document.Title);
    }

    [Fact]
    public void BaseUri_IgnoresDataAndJavaScriptBaseUrls()
    {
        using var context = new BrowsingContext();
        var document = Load(context, "<base href='data:/,test'><base href='https://example.org/'>");
        Assert.Equal("https://example.com/dir/page.html", document.BaseUri);

        document.QuerySelector("base")!.Remove();
        Assert.Equal("https://example.org/", document.BaseUri);

        document.QuerySelector("base")!.SetAttribute("href", "javascript:void(0)");
        Assert.Equal("https://example.com/dir/page.html", document.BaseUri);
    }

    [Fact]
    public void BaseUri_OfAClone_IsTheBaseUrlOfTheSource()
    {
        using var context = new BrowsingContext();
        var document = Load(context, "<base href='https://example.org/base/'>");
        var shallow = (Document)document.CloneNode(subtree: false);
        var deep = (Document)document.CloneNode(subtree: true);
        document.QuerySelector("base")!.Remove();
        Assert.Equal("https://example.com/dir/page.html", document.BaseUri);
        Assert.Equal("https://example.org/base/", shallow.BaseUri);
        Assert.Equal("https://example.org/base/", deep.BaseUri);

        deep.QuerySelector("base")!.SetAttribute("href", "sub/");
        Assert.Equal("https://example.com/dir/sub/", deep.BaseUri);

        var srcdoc = context.Navigate("https://example.com/", _ => "<base href='https://example.com/base/'><iframe srcdoc='x'></iframe>");
        context.EventLoop.RunUntilIdle();
        var frameDocument = ((HtmlIFrameElement)srcdoc.QuerySelector("iframe")!).ContentDocument!;
        var clone = (Document)frameDocument.CloneNode(subtree: false);
        Assert.Equal("https://example.com/base/", clone.BaseUri);

        var baseElement = clone.CreateElement("base");
        baseElement.SetAttribute("href", "sub/");
        clone.AppendChild(baseElement);
        Assert.Equal("https://example.com/base/sub/", clone.BaseUri);
    }

    [Fact]
    public void Navigate_DataUrl()
    {
        using var context = new BrowsingContext();
        var document = Load(context, "<iframe src='data:text/html,<p>data</p>#fragment'></iframe>");
        var frame = context.Children[0];

        // The document of a data: URL has an opaque origin
        Assert.Equal("data:text/html,<p>data</p>#fragment", frame.Document.Url);
        Assert.Equal("<p>data</p>", frame.Document.Body!.InnerHtml);
        Assert.Equal("null", frame.Document.SerializeOrigin());
        Assert.Null(((HtmlIFrameElement)document.QuerySelector("iframe")!).ContentDocument);
    }

    [Fact]
    public void Navigate_ResolvesTheUrlAgainstTheActiveDocument()
    {
        using var context = new BrowsingContext();
        Load(context, "<p>first</p>");

        Url? requestedUrl = null;
        var document = context.Navigate("next.html#top", url =>
        {
            requestedUrl = url;
            return "<p>second</p>";
        });

        Assert.Equal("https://example.com/dir/next.html#top", requestedUrl!.Href);
        Assert.Equal("https://example.com/dir/next.html#top", document.Url);
        Assert.Same(document, context.Document);
        Assert.Same(context.Window, document.DefaultView);
    }

    [Fact]
    public void Navigate_WithoutUrl_LoadsAboutBlank()
    {
        using var context = new BrowsingContext();
        Url? requestedUrl = null;
        var document = context.Navigate(url =>
        {
            requestedUrl = url;
            return "<p>content</p>";
        });

        Assert.Equal("about:blank", requestedUrl!.Href);
        Assert.Equal("about:blank", document.Url);
        Assert.Same(document, context.Document);
        Assert.Equal("content", document.QuerySelector("p")!.TextContent);

        var xml = context.Navigate(_ => new DocumentResource("<root/>") { Headers = [new("Content-Type", "application/xml")] });
        Assert.Same(xml, context.Document);
        Assert.Equal("root", xml.DocumentElement!.LocalName);
    }

    [Fact]
    public void Navigate_XmlWithAnInvalidByte_ShowsTheWellFormednessError()
    {
        // An encoding error is a fatal error of the XML parser (Acid3 test 70): the document shows the error
        using var context = new BrowsingContext();
        byte[] content = [.. "<root><fail>"u8, 0xBF, .. "</fail><test/></root>"u8];
        var document = context.Navigate(_ => new DocumentResource(content) { Headers = [new("Content-Type", "application/xml;charset=utf-8")] });
        Assert.Equal("parsererror", document.DocumentElement!.LocalName);
        Assert.Empty(document.GetElementsByTagName("test"));
    }

    [Fact]
    public async Task NavigateAsync_WithoutUrl()
    {
        using var context = new BrowsingContext();
        var document = await context.NavigateAsync(_ => "<p>content</p>", TestContext.Current.CancellationToken);
        Assert.Same(document, context.Document);
        Assert.Equal("about:blank", document.Url);

        var resource = await context.NavigateAsync(_ => new DocumentResource("<p>resource</p>"), TestContext.Current.CancellationToken);
        Assert.Same(resource, context.Document);
        Assert.Equal("resource", resource.QuerySelector("p")!.TextContent);
    }

    [Fact]
    public void Navigate_HistoryHandling()
    {
        // The navigation from the initial about:blank document replaces its entry
        using var context = new BrowsingContext();
        var first = Load(context, "<p>first</p>");
        Assert.Equal(1u, context.Window.History.Length);

        var second = Load(context, "<p>second</p>", "https://example.com/next.html");
        Assert.Equal(2u, context.Window.History.Length);
        Assert.True(first.IsInBackForwardCache);
        Assert.NotNull(second.DefaultView);

        // A navigation to the same URL replaces the entry
        Load(context, "<p>third</p>", "https://example.com/next.html");
        Assert.Equal(2u, context.Window.History.Length);
        Assert.Equal("third", context.Document.QuerySelector("p")!.TextContent);
    }

    [Fact]
    public void Navigate_DocumentResource_Bytes()
    {
        using var context = new BrowsingContext();
        var document = context.Navigate("https://example.com/", _ => new DocumentResource(System.Text.Encoding.Latin1.GetBytes("<p>é</p>")) { Headers = [new("Content-Type", "text/html; charset=iso-8859-1")] });
        Assert.Equal("windows-1252", document.CharacterSet);
        Assert.Equal("é", document.QuerySelector("p")!.TextContent);
    }

    [Theory]
    [InlineData(null, "text/html")]
    [InlineData("invalid", "text/plain")]
    [InlineData("*/*", "text/plain")]
    [InlineData("TEXT/XML", "text/xml")]
    [InlineData("application/xhtml+xml; charset=utf-8", "application/xhtml+xml")]
    [InlineData("text/plain, application/xml", "application/xml")]
    [InlineData("application/xml, */*", "application/xml")]
    public void Navigate_DocumentResource_ContentType(string? contentType, string expected)
    {
        using var context = new BrowsingContext();
        var document = context.Navigate("https://example.com/", _ => new DocumentResource("<root/>") { Headers = contentType is null ? [] : [new("content-type", contentType)] });
        Assert.Equal(expected, document.ContentType);
    }

    [Theory]
    [InlineData("invalid")]
    [InlineData("*/*")]
    public void Navigate_DocumentResource_ContentTypeWithoutMimeType_SniffsHtml(string contentType)
    {
        // https://mimesniff.spec.whatwg.org/#rules-for-identifying-an-unknown-mime-type: a Content-Type that gives no MIME type is sniffed
        using var context = new BrowsingContext();
        var document = context.Navigate("https://example.com/", _ => new DocumentResource("  <!DOCTYPE html><p>sniffed</p>") { Headers = [new("content-type", contentType)] });
        Assert.Equal("text/html", document.ContentType);
        Assert.Equal("sniffed", document.QuerySelector("p")!.TextContent);
    }

    [Theory]
    [InlineData("application/octet-stream", "text")]
    [InlineData("text/plain", "PK\u0003\u0004")]
    [InlineData("text/plain; charset=ISO-8859-1", "\u0001")]
    [InlineData("text/plain; charset=iso-8859-1", "\u0001")]
    [InlineData("text/plain; charset=UTF-8", "\u0001")]
    public void Navigate_BinaryResource_IsADownload(string contentType, string content)
    {
        // https://mimesniff.spec.whatwg.org/#supplied-mime-type-detection-algorithm: the text/plain type of Apache is sniffed
        var downloads = new List<string>();
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            DocumentLoader = new DelegateDocumentLoader((_, _) => ValueTask.FromResult<DocumentResource?>(new DocumentResource(System.Text.Encoding.Latin1.GetBytes(content)) { Headers = [new("Content-Type", contentType)] })),
            DownloadStarted = (_, download) => downloads.Add(download.Url),
        });

        var document = Load(context, "<p>current</p>");
        context.Window.Location.Assign("file");
        context.EventLoop.RunUntilIdle();
        Assert.Same(document, context.Document);
        Assert.Equal(["https://example.com/dir/file"], downloads);
    }

    [Theory]
    [InlineData("text/plain", "<p>text</p>", null)]
    [InlineData("text/plain;charset=UTF-8", "\u0001", null)]
    [InlineData("text/plain", "\u0001", "nosniff")]
    public void Navigate_TextPlainResource_IsATextDocument(string contentType, string content, string? contentTypeOptions)
    {
        using var context = new BrowsingContext();
        var document = context.Navigate("https://example.com/", _ => new DocumentResource(System.Text.Encoding.Latin1.GetBytes(content))
        {
            Headers = contentTypeOptions is null ? [new("Content-Type", contentType)] : [new("Content-Type", contentType), new("X-Content-Type-Options", contentTypeOptions)],
        });
        Assert.Equal("text/plain", document.ContentType);
        Assert.Null(document.QuerySelector("p"));
    }

    [Fact]
    public void Navigate_DocumentResource_CharsetOfSeveralContentTypeHeaders()
    {
        // https://fetch.spec.whatwg.org/#concept-header-extract-mime-type: the charset of a previous header with the same essence is kept
        using var context = new BrowsingContext();
        var document = context.Navigate("https://example.com/", _ => new DocumentResource(System.Text.Encoding.Latin1.GetBytes("<p>é</p>"))
        {
            Headers = [new("Content-Type", "text/html; charset=iso-8859-1"), new("Content-Type", "text/html")],
        });
        Assert.Equal("windows-1252", document.CharacterSet);
    }

    [Fact]
    public void Navigate_DocumentResource_ErrorStatus_DisplaysTheBody()
    {
        using var context = new BrowsingContext();
        var document = context.Navigate("https://example.com/", _ => new DocumentResource("<p>not found</p>") { StatusCode = 404 });
        Assert.Equal("not found", document.QuerySelector("p")!.TextContent);
    }

    [Theory]
    [InlineData(204, null)]
    [InlineData(205, null)]
    [InlineData(200, "attachment")]
    [InlineData(200, " ATTACHMENT ; filename=\"a.html\"")]
    public void Navigate_ResponseWithoutDocument_KeepsTheActiveDocument(int statusCode, string? contentDisposition)
    {
        // https://html.spec.whatwg.org/multipage/browsing-the-web.html#populating-a-session-history-entry
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            DocumentLoader = new DelegateDocumentLoader((_, _) => ValueTask.FromResult<DocumentResource?>(new DocumentResource("<p>new</p>")
            {
                StatusCode = statusCode,
                Headers = contentDisposition is null ? [] : [new("Content-Disposition", contentDisposition)],
            })),
        });

        var document = Load(context, "<p>current</p>");
        context.Window.Location.Assign("next.html");
        context.EventLoop.RunUntilIdle();
        Assert.Same(document, context.Document);
        Assert.Equal("https://example.com/dir/page.html", document.Url);
        Assert.Equal(1u, context.Window.History.Length);

        Assert.Same(document, context.Navigate("other.html", _ => new DocumentResource("<p>new</p>") { StatusCode = statusCode, Headers = contentDisposition is null ? [] : [new("Content-Disposition", contentDisposition)] }));
        Assert.Same(document, context.Document);
    }

    [Fact]
    public void Navigate_InlineContentDisposition_CreatesADocument()
    {
        using var context = new BrowsingContext();
        var document = context.Navigate("https://example.com/", _ => new DocumentResource("<p>new</p>") { Headers = [new("Content-Disposition", "inline; filename=attachment")] });
        Assert.Equal("new", document.QuerySelector("p")!.TextContent);
    }

    [Fact]
    public async Task Iframe_NoContentResponse_DoesNotDelayTheLoadEvent()
    {
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            DocumentLoader = new DelegateDocumentLoader(async (_, _) =>
            {
                await Task.Yield();
                return new DocumentResource("<p>new</p>") { StatusCode = 204 };
            }),
        });

        var document = context.Navigate("https://example.com/", _ => "<iframe src='child.html'></iframe>");
        var iframe = (HtmlIFrameElement)document.QuerySelector("iframe")!;
        var initialDocument = iframe.ContentDocument;
        var events = new List<string>();
        context.Window.AddEventListener("load", _ => events.Add("window load"));
        await context.EventLoop.RunUntilIdleAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["window load"], events);
        Assert.Same(initialDocument, iframe.ContentDocument);
        Assert.Equal("about:blank", iframe.ContentDocument!.Url);
    }

    [Fact]
    public void Iframe_Bytes_InheritsTheEncodingOfASameOriginParent()
    {
        var child = LoadIframeDocument("<iframe src='child.html'></iframe>"u8.ToArray(), "text/html; charset=windows-1251", [.. "<p>"u8, 0xE9]);
        Assert.Equal("windows-1251", child.CharacterSet);
        Assert.Equal("\U00000439", child.QuerySelector("p")!.TextContent);
    }

    [Fact]
    public void Iframe_Bytes_DoesNotInheritTheEncodingOfACrossOriginParent()
    {
        var child = LoadIframeDocument("<iframe src='https://other.example/child.html'></iframe>"u8.ToArray(), "text/html; charset=windows-1251", [.. "<p>"u8, 0xE9]);
        Assert.Equal("windows-1252", child.CharacterSet);
        Assert.Equal("é", child.QuerySelector("p")!.TextContent);
    }

    [Fact]
    public void Iframe_Bytes_DoesNotInheritUtf16()
    {
        var child = LoadIframeDocument([0xFF, 0xFE, .. System.Text.Encoding.Unicode.GetBytes("<iframe src='child.html'></iframe>")], "text/html", [.. "<p>"u8, 0xE9]);
        Assert.Equal("windows-1252", child.CharacterSet);
        Assert.Equal("é", child.QuerySelector("p")!.TextContent);
    }

    [Fact]
    public void Iframe_Bytes_MetaCharsetOverridesTheEncodingOfTheParent()
    {
        var child = LoadIframeDocument("<iframe src='child.html'></iframe>"u8.ToArray(), "text/html; charset=utf-8", [.. "<meta charset=windows-1251><p>"u8, 0xE9]);
        Assert.Equal("windows-1251", child.CharacterSet);
        Assert.Equal("\U00000439", child.QuerySelector("p")!.TextContent);
    }

    private static Document LoadIframeDocument(byte[] parent, string parentContentType, byte[] child)
    {
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            DocumentLoader = new DelegateDocumentLoader((_, _) => ValueTask.FromResult<DocumentResource?>(new DocumentResource(child))),
        });

        var document = context.Navigate("https://example.com/", _ => new DocumentResource(parent) { Headers = [new("Content-Type", parentContentType)] });
        context.EventLoop.RunUntilIdle();
        // The navigable gives access to the document of a cross-origin iframe (contentDocument is null)
        return ((HtmlIFrameElement)document.QuerySelector("iframe")!).ContentNavigable!.Document;
    }

    [Fact]
    public void Navigate_DocumentResource_Xml()
    {
        using var context = new BrowsingContext();
        var document = context.Navigate("https://example.com/image.svg", _ => new DocumentResource("<svg xmlns='http://www.w3.org/2000/svg'><rect/></svg>") { Headers = [new("Content-Type", "image/svg+xml")] });
        context.EventLoop.RunUntilIdle();
        Assert.Same(document, context.Document);
        Assert.Equal("image/svg+xml", document.ContentType);
        Assert.Equal("svg", document.DocumentElement!.LocalName);
        Assert.Equal(DocumentReadyState.Complete, document.ReadyState);
    }

    [Fact]
    public void Navigate_DocumentResource_Url()
    {
        using var context = new BrowsingContext();
        var document = context.Navigate("https://example.com/", _ => new DocumentResource("") { Url = "https://example.com/redirected.html" });
        Assert.Equal("https://example.com/redirected.html", document.Url);
    }

    [Fact]
    public void Navigate_DocumentResource_Null_IsANetworkError()
    {
        using var context = new BrowsingContext();
        var document = context.Navigate("https://example.com/", _ => (DocumentResource?)null);
        Assert.Same(document, context.Document);
        Assert.Equal("null", context.Window.Origin);
    }

    [Fact]
    public async Task Navigate_AbortsTheOngoingNavigation()
    {
        var pending = new TaskCompletionSource<DocumentResource?>();
        CancellationToken loaderToken = default;
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            DocumentLoader = new DelegateDocumentLoader((url, cancellationToken) =>
            {
                loaderToken = cancellationToken;
                return new ValueTask<DocumentResource?>(pending.Task);
            }),
        });

        context.Navigate("https://example.com/loaded.html");
        context.EventLoop.RunUntilIdle();
        Assert.False(loaderToken.IsCancellationRequested);

        var document = Load(context, "<p>provided</p>");
        Assert.True(loaderToken.IsCancellationRequested);

        pending.SetResult(new DocumentResource("<p>loaded</p>"));
        await context.EventLoop.RunUntilIdleAsync(TestContext.Current.CancellationToken);
        Assert.Same(document, context.Document);
    }

    [Fact]
    public void Navigate_InvalidArguments()
    {
        using var context = new BrowsingContext();
        Assert.Throws<ArgumentException>(() => context.Navigate("javascript:'x'", _ => "<p>x</p>"));
        Assert.Throws<ArgumentException>(() => context.Navigate("http://[invalid", _ => "<p>x</p>"));
        Assert.Throws<InvalidOperationException>(() => context.Navigate("https://example.com/", _ => (string)null!));

        Load(context, "<iframe></iframe>");
        var child = context.Children[0];
        context.Document.QuerySelector("iframe")!.Remove();
        Assert.True(child.IsDestroyed);
        Assert.Throws<InvalidOperationException>(() => child.Navigate("https://example.com/", _ => "<p>x</p>"));
    }

    [Fact]
    public void Navigate_NestedBrowsingContext()
    {
        using var context = new BrowsingContext();
        var document = Load(context, "<iframe></iframe>");
        var iframe = (HtmlIFrameElement)document.QuerySelector("iframe")!;
        var events = new List<string>();
        iframe.AddEventListener("load", _ => events.Add("iframe load"));

        var frameDocument = context.Children[0].Navigate("frame.html", _ => "<p>frame</p>");
        Assert.Same(frameDocument, iframe.ContentDocument);
        Assert.Equal("https://example.com/dir/frame.html", frameDocument.Url);

        context.EventLoop.RunUntilIdle();
        Assert.Equal(["iframe load"], events);
    }

    [Fact]
    public void Window_Base64()
    {
        using var context = new BrowsingContext();
        var window = context.Window;
        Assert.Equal("aGVsbG8=", window.Btoa("hello"));
        Assert.Equal("hello", window.Atob(" aGVs bG8= "));
        Assert.Equal("InvalidCharacterError", Assert.Throws<DomException>(() => window.Btoa("Ā")).Name);
        Assert.Equal("InvalidCharacterError", Assert.Throws<DomException>(() => window.Atob("a")).Name);
    }

    [Theory]
    [InlineData("", "")]
    [InlineData(" \t\r\n\f ", "")]
    [InlineData("YWJj", "abc")]
    [InlineData("YWI=", "ab")]
    [InlineData("YWI", "ab")]
    [InlineData("YQ==", "a")]
    [InlineData("YQ", "a")]
    [InlineData("YR==", "a")]
    [InlineData("YQ= =", "a")]
    [InlineData("YW\fJj YW\nI=", "abcab")]
    [InlineData("+/+/", "\u00FB\u00FF\u00BF")]
    [InlineData("YQ=", null)]
    [InlineData("Y", null)]
    [InlineData("=", null)]
    [InlineData("====", null)]
    [InlineData("YWJj=", null)]
    [InlineData("YWJj====", null)]
    [InlineData("YQ==YQ==", null)]
    [InlineData("YW-_", null)]
    [InlineData("YWJ\u00A0", null)]
    public void Atob_ForgivingBase64(string data, string? expected)
    {
        using var context = new BrowsingContext();
        var window = Load(context, "").DefaultView!;

        // The base class library does not ignore the form feeds
        foreach (var value in (string[])[data, "\f" + data])
        {
            if (expected is null)
            {
                Assert.Equal("InvalidCharacterError", Assert.Throws<DomException>(() => window.Atob(value)).Name);
            }
            else
            {
                Assert.Equal(expected, window.Atob(value));
            }
        }
    }

    [Fact]
    public void EventLoop_IsSharedByTheBrowsingContextGroup()
    {
        using var context = new BrowsingContext();
        using var other = new BrowsingContext();
        var document = Load(context, "<iframe srcdoc='<p>x</p>'></iframe>");
        var nested = ((HtmlIFrameElement)document.QuerySelector("iframe")!).ContentWindow!.BrowsingContext!;

        Assert.NotSame(context.EventLoop, other.EventLoop);
        Assert.Same(context.EventLoop, nested.EventLoop);
    }

    [Fact]
    public void EventLoop_RunsOnlyTheTasksOfItsBrowsingContextGroup()
    {
        using var context = new BrowsingContext();
        using var other = new BrowsingContext();
        var log = new List<string>();
        context.Window.SetTimeout(() => log.Add("context"), 0);
        other.Window.SetTimeout(() => log.Add("other"), 0);

        context.EventLoop.RunUntilIdle();
        Assert.Equal(["context"], log);

        other.EventLoop.RunUntilIdle();
        Assert.Equal(["context", "other"], log);
    }

    [Fact]
    public void EventLoop_TimeProviderIsNotShared()
    {
        var clock = new FakeTimeProvider();
        using var context = new BrowsingContext(new BrowsingContextOptions { TimeProvider = clock });
        using var other = new BrowsingContext();

        Assert.Same(clock, context.EventLoop.TimeProvider);
        Assert.Same(TimeProvider.System, other.EventLoop.TimeProvider);
    }

    [Fact]
    public void DocumentWithoutBrowsingContext_MutationObserversAreNotNotified()
    {
        var document = HtmlDocumentParser.ParseDocument("<body>");
        var calls = 0;
        var observer = new MutationObserver((_, _) => calls++);
        observer.Observe(document.Body!, new MutationObserverInit { ChildList = true });

        document.Body!.AppendChild(document.CreateElement("p"));
        Assert.Equal(0, calls);
        Assert.Single(observer.TakeRecords());
    }

    [Fact]
    public void MutationObserver_IsNotifiedByTheEventLoopOfTheObservedDocument()
    {
        using var context = new BrowsingContext();
        var document = Load(context, "<body>");
        var calls = 0;
        var observer = new MutationObserver((records, _) => calls += records.Count);
        observer.Observe(document.Body!, new MutationObserverInit { ChildList = true });

        document.Body!.AppendChild(document.CreateElement("p"));
        Assert.Equal(0, calls);
        context.EventLoop.PerformMicrotaskCheckpoint();
        Assert.Equal(1, calls);
    }

    [Fact]
    public void MutationObserver_OfTemplateContents_IsNotifiedByTheEventLoopOfTheDocument()
    {
        using var context = new BrowsingContext();
        var document = Load(context, "<template></template>");
        var content = ((HtmlTemplateElement)document.QuerySelector("template")!).Content;
        var calls = 0;
        var observer = new MutationObserver((records, _) => calls += records.Count);
        observer.Observe(content, new MutationObserverInit { ChildList = true });

        content.AppendChild(content.OwnerDocument!.CreateElement("p"));
        Assert.Equal(0, calls);
        context.EventLoop.PerformMicrotaskCheckpoint();
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RunTask_RunsWithoutTheSynchronizationContextOfTheThreadAndRestoresIt(bool throws)
    {
        using var context = new BrowsingContext();
        var eventLoop = context.EventLoop;
        var synchronizationContext = new SynchronizationContext();
        var contexts = new List<SynchronizationContext?>();
        eventLoop.QueueTask(() =>
        {
            contexts.Add(SynchronizationContext.Current);
            eventLoop.QueueMicrotask(() => contexts.Add(SynchronizationContext.Current));
            if (throws)
                throw new InvalidOperationException("task");
        });

        var originalContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(synchronizationContext);
        try
        {
            if (throws)
            {
                Assert.Throws<InvalidOperationException>(() => eventLoop.RunTask());
            }
            else
            {
                Assert.True(eventLoop.RunTask());
            }

            Assert.Same(synchronizationContext, SynchronizationContext.Current);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(originalContext);
        }

        Assert.Equal(throws ? [null] : [null, null], contexts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PerformMicrotaskCheckpoint_RunsWithoutTheSynchronizationContextOfTheThreadAndRestoresIt(bool throws)
    {
        using var context = new BrowsingContext();
        var eventLoop = context.EventLoop;
        var synchronizationContext = new SynchronizationContext();
        var contexts = new List<SynchronizationContext?>();
        eventLoop.QueueMicrotask(() =>
        {
            contexts.Add(SynchronizationContext.Current);
            if (throws)
                throw new InvalidOperationException("microtask");
        });

        var originalContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(synchronizationContext);
        try
        {
            if (throws)
            {
                Assert.Throws<InvalidOperationException>(eventLoop.PerformMicrotaskCheckpoint);
            }
            else
            {
                eventLoop.PerformMicrotaskCheckpoint();
            }

            Assert.Same(synchronizationContext, SynchronizationContext.Current);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(originalContext);
        }

        Assert.Equal([null], contexts);
    }

    [Fact]
    public void Dispose_DiscardsThePendingTasksAndDestroysTheDocuments()
    {
        using var context = new BrowsingContext();
        var document = Load(context, "<iframe srcdoc='<p>x</p>'></iframe>");
        var frameDocument = ((HtmlIFrameElement)document.QuerySelector("iframe")!).ContentDocument!;
        var eventLoop = context.EventLoop;
        var log = new List<string>();
        context.Window.SetTimeout(() => log.Add("timeout"), 0);
        context.Window.QueueMicrotask(() => log.Add("microtask"));
        eventLoop.QueueTask(() => log.Add("task"));

        context.Dispose();
        Assert.True(context.IsDestroyed);
        Assert.True(eventLoop.IsDisposed);
        Assert.Null(document.DefaultView);
        Assert.Null(frameDocument.DefaultView);
        Assert.False(eventLoop.HasPendingWork);
        Assert.Null(eventLoop.PromoteDueTimers());

        // The tasks queued after the disposal are ignored
        eventLoop.QueueTask(() => log.Add("late task"));
        eventLoop.QueueMicrotask(() => log.Add("late microtask"));
        eventLoop.RunUntilIdle();
        Assert.Empty(log);

        context.Dispose();
    }

    [Fact]
    public async Task Dispose_CancelsTheDocumentLoaderAndStopsTheEventLoop()
    {
        var canceled = new TaskCompletionSource();
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            DocumentLoader = new DelegateDocumentLoader(async (_, cancellationToken) =>
            {
                // Not a callback registered on the token: the continuation of Task.Delay can run synchronously in Cancel, before
                // the callbacks registered first, and leaving the method would then unregister the callback before it runs
                try
                {
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    canceled.TrySetResult();
                    throw;
                }

                return null;
            }),
        });

        context.Navigate("https://example.com/", _ => "<iframe src='child.html'></iframe>");
        var eventLoop = context.EventLoop;
        eventLoop.RunUntilIdle();
        Assert.True(eventLoop.HasPendingOperations);

        // RunUntilIdleAsync waits for the document of the iframe, until the browsing context is disposed
        var run = eventLoop.RunUntilIdleAsync(TestContext.Current.CancellationToken);
        Assert.False(run.IsCompleted);
        context.Dispose();
        await run.WaitAsync(TestContext.Current.CancellationToken);
        await canceled.Task.WaitAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public void Dispose_NestedBrowsingContext_Throws()
    {
        using var context = new BrowsingContext();
        var document = Load(context, "<iframe></iframe>");
        var nested = ((HtmlIFrameElement)document.QuerySelector("iframe")!).ContentWindow!.BrowsingContext!;

        Assert.Throws<InvalidOperationException>(nested.Dispose);
        Assert.False(nested.IsDestroyed);
    }

    [Fact]
    public void Options_DocumentActivated_IsInvokedForTheNavigationsButNotForTheInitialDocuments()
    {
        var activated = new List<string>();
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            DocumentActivated = (callbackContext, document) => activated.Add((callbackContext.BrowsingContext!.Parent is null ? "top " : "frame ") + document.Url),
        });

        Assert.Empty(activated);
        Load(context, "<iframe srcdoc='<p>x'></iframe>", "https://example.com/a");
        Load(context, "<p>b", "https://example.com/b");

        Assert.Equal(["top https://example.com/a", "frame about:srcdoc", "top https://example.com/b"], activated);
    }

    [Fact]
    public void Options_BrowsingContextCreatedAndDestroyed_AreInvokedForTheIframes()
    {
        var calls = new List<string>();
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            BrowsingContextCreated = callbackContext => calls.Add($"created {callbackContext.BrowsingContext!.Name} {callbackContext.BrowsingContext.Document.Url} {callbackContext.BrowsingContext.Parent is not null}"),
            BrowsingContextDestroyed = callbackContext => calls.Add($"destroyed {callbackContext.BrowsingContext!.Name} {callbackContext.BrowsingContext.IsDestroyed}"),
        });

        var document = Load(context, "<iframe name=child></iframe>");
        Assert.Equal(["created child about:blank True"], calls);

        document.QuerySelector("iframe")!.Remove();
        Assert.Equal(["created child about:blank True", "destroyed child True"], calls);

        context.Dispose();
        Assert.Equal(["created child about:blank True", "destroyed child True", "destroyed  True"], calls);
    }

    [Fact]
    public void Options_Callbacks_ReceiveTheContextOfTheBrowsingContext()
    {
        var created = new List<(CallbackContext Context, string? Url)>();
        var activated = new List<(CallbackContext Context, Document Document)>();
        var options = new BrowsingContextOptions
        {
            BrowsingContextCreated = callbackContext => created.Add((callbackContext, callbackContext.Document?.Url)),
            DocumentActivated = (callbackContext, document) => activated.Add((callbackContext, document)),
        };
        using var context = new BrowsingContext(options);

        var document = Load(context, "<iframe srcdoc='<p>x'></iframe>", "https://example.com/a");
        var iframe = (HtmlIFrameElement)document.QuerySelector("iframe")!;
        var frameDocument = iframe.ContentDocument!;

        var (createdContext, createdUrl) = Assert.Single(created);
        Assert.Same(options, createdContext.Options);
        Assert.Same(frameDocument.BrowsingContext, createdContext.BrowsingContext);
        Assert.Same(context, createdContext.BrowsingContext!.Parent);
        Assert.Equal("about:blank", createdUrl);

        Assert.Equal(2, activated.Count);
        Assert.Same(context, activated[0].Context.BrowsingContext);
        Assert.Same(document, activated[0].Document);
        Assert.Same(frameDocument.BrowsingContext, activated[1].Context.BrowsingContext);
        Assert.Same(frameDocument, activated[1].Document);
        Assert.All(activated, item => Assert.Same(item.Context.Window, item.Context.Global));
    }

    [Fact]
    public void Options_CallbackContext_TellsWhereTheCallbackWasRaised()
    {
        #region WebPlatform_CallbackContext
        var log = new List<string>();
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            // The first argument of every callback is a CallbackContext: the browsing context, the window or the worker,
            // and the document where the callback was raised
            DocumentActivated = (callbackContext, document) => log.Add((callbackContext.BrowsingContext!.Parent is null ? "page " : "frame ") + document.Url),
            BrowsingContextCreated = callbackContext => log.Add("created a frame in " + callbackContext.BrowsingContext!.Parent!.Document.Url),
        });

        context.Navigate("https://example.com/", _ => "<iframe srcdoc='<p>x'></iframe>");
        context.EventLoop.RunUntilIdle();
        #endregion

        Assert.Equal(["page https://example.com/", "created a frame in https://example.com/", "frame about:srcdoc"], log);
    }

    [Fact]
    public void Options_SameDocumentNavigated_IsInvokedForTheFragmentNavigations()
    {
        var urls = new List<string>();
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            SameDocumentNavigated = callbackContext => urls.Add(callbackContext.BrowsingContext!.Document.Url),
        });
        var document = Load(context, "<p id=a>a", "https://example.com/page");

        document.DefaultView!.Location.Hash = "a";
        context.EventLoop.RunUntilIdle();

        Assert.Equal(["https://example.com/page#a"], urls);
    }

    [Fact]
    public void Viewport_CanBeChangedAtRuntime()
    {
        var clock = new FakeTimeProvider();
        using var context = new BrowsingContext(new BrowsingContextOptions { TimeProvider = clock });
        var document = Load(context, "<style>@media (prefers-color-scheme: dark) { p { color: white } }</style><p>x");
        var window = document.DefaultView!;
        var resizes = 0;
        window.AddEventListener("resize", _ => resizes++);
        Assert.Same(ViewportOptions.Default, context.Viewport);

        context.Viewport = context.Viewport with { Width = 1024, Height = 768, PreferredColorScheme = PreferredColorScheme.Dark };
        clock.Advance(TimeSpan.FromMilliseconds(50));
        context.EventLoop.RunUntilIdle();

        Assert.Equal((1024, 768), (window.InnerWidth, window.InnerHeight));
        Assert.True(window.MatchMedia("(prefers-color-scheme: dark)").Matches);
        Assert.Equal("rgb(255, 255, 255)", window.GetComputedStyle(document.QuerySelector("p")!).Color);
        Assert.Equal(1, resizes);
    }

    [Fact]
    public void PrefersColorScheme_FollowsPageColorScheme()
    {
        #region PreferredColorScheme_PageColorScheme
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            Viewport = new ViewportOptions { PreferredColorScheme = PreferredColorScheme.Light },
        });
        var document = context.Navigate("https://example.com/", _ => """
            <!DOCTYPE html>
            <meta name="color-scheme" content="dark">
            """);
        var window = document.DefaultView!;

        // The page only supports the dark color scheme
        Assert.True(window.MatchMedia("(prefers-color-scheme: dark)").Matches);

        // The page supports both color schemes: the preference of the user applies
        document.QuerySelector("meta")!.SetAttribute("content", "light dark");
        Assert.True(window.MatchMedia("(prefers-color-scheme: light)").Matches);
        #endregion
    }

    [Fact]
    public void PrefersColorScheme_PageColorScheme_FiresChangeEvent()
    {
        var clock = new FakeTimeProvider();
        using var context = new BrowsingContext(new BrowsingContextOptions { TimeProvider = clock });
        var document = Load(context, "<p>x");
        var query = document.DefaultView!.MatchMedia("(prefers-color-scheme: dark)");
        var changes = new List<bool>();
        query.AddEventListener("change", _ => changes.Add(query.Matches));

        var meta = document.CreateElement("meta");
        meta.SetAttribute("name", "color-scheme");
        meta.SetAttribute("content", "only dark");
        document.Head!.AppendChild(meta);
        clock.Advance(TimeSpan.FromMilliseconds(50));
        context.EventLoop.RunUntilIdle();

        meta.Remove();
        clock.Advance(TimeSpan.FromMilliseconds(50));
        context.EventLoop.RunUntilIdle();

        Assert.Equal([true, false], changes);
    }

    [Fact]
    public void Viewport_NestedBrowsingContext_Throws()
    {
        using var context = new BrowsingContext();
        var document = Load(context, "<iframe></iframe>");
        var nested = ((HtmlIFrameElement)document.QuerySelector("iframe")!).ContentWindow!.BrowsingContext!;

        Assert.Equal(ViewportOptions.Default, nested.Viewport);
        Assert.Throws<InvalidOperationException>(() => nested.Viewport = new ViewportOptions { Width = 10, Height = 10 });
    }

    [Fact]
    public void IsOffline_ChangesNavigatorOnLineAndFiresTheEvents()
    {
        using var context = new BrowsingContext();
        var document = Load(context, "<iframe></iframe>");
        var window = document.DefaultView!;
        var frameWindow = ((HtmlIFrameElement)document.QuerySelector("iframe")!).ContentWindow!;
        var events = new List<string>();
        window.AddEventListener("offline", e => events.Add("top " + e.Type));
        window.AddEventListener("online", e => events.Add("top " + e.Type));
        frameWindow.AddEventListener("offline", e => events.Add("frame " + e.Type));

        context.IsOffline = true;
        context.EventLoop.RunUntilIdle();
        Assert.False(window.Navigator.OnLine);
        Assert.False(frameWindow.Navigator.OnLine);
        Assert.True(frameWindow.BrowsingContext!.IsOffline);

        context.IsOffline = false;
        context.EventLoop.RunUntilIdle();
        Assert.True(window.Navigator.OnLine);
        Assert.Equal(["top offline", "frame offline", "top online"], events);
    }

    [Fact]
    public void Reload_LoadsTheDocumentAgain()
    {
        var count = 0;
        var loader = new DelegateDocumentLoader((_, _) => ValueTask.FromResult<DocumentResource?>(new DocumentResource($"<p>{++count}")));
        using var context = new BrowsingContext(new BrowsingContextOptions { DocumentLoader = loader });
        context.Navigate("https://example.com/");
        context.EventLoop.RunUntilIdle();
        Assert.Equal("1", context.Document.Body!.TextContent);

        context.Reload();
        context.EventLoop.RunUntilIdle();

        Assert.Equal("2", context.Document.Body!.TextContent);
        Assert.Equal("https://example.com/", context.Document.Url);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Navigate_ReplacesTheOngoingReloadOrTraversal(bool isTraversal)
    {
        var hangs = false;
        var canceled = 0;
        var loader = new DelegateDocumentLoader(async (url, cancellationToken) =>
        {
            if (hangs && !url.EndsWith("/c", StringComparison.Ordinal))
            {
                // Not disposed: the delay is canceled first, and its continuation could remove the callback before it runs
                _ = cancellationToken.Register(() => canceled++);
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }

            return new DocumentResource("<title>" + url + "</title>");
        });
        using var context = new BrowsingContext(new BrowsingContextOptions { DocumentLoader = loader, BackForwardCacheSize = 0 });
        context.Navigate("https://example.com/a");
        context.EventLoop.RunUntilIdle();
        context.Navigate("https://example.com/b");
        context.EventLoop.RunUntilIdle();
        hangs = true;
        if (isTraversal)
        {
            context.Window.History.Back();
        }
        else
        {
            context.Reload();
        }

        context.EventLoop.RunUntilIdle();
        Assert.True(context.IsNavigating);

        // The navigations of the page are ignored until the reload or the traversal ends
        context.Window.Location.Assign("https://example.com/c");
        context.EventLoop.RunUntilIdle();
        Assert.Equal(0, canceled);

        context.Navigate("https://example.com/c");
        context.EventLoop.RunUntilIdle();

        Assert.Equal(1, canceled);
        Assert.False(context.IsNavigating);
        Assert.Equal("https://example.com/c", context.Document.Url);
        Assert.Equal(3u, context.Window.History.Length);

        hangs = false;
        context.Window.History.Back();
        context.EventLoop.RunUntilIdle();
        Assert.Equal("https://example.com/b", context.Document.Url);
    }

    // The traversal ends without document, or another navigation replaces it: the session history stays at the entry of the
    // active document, and the page can navigate. "same-document" entries of the page do not stop the traversal.
    [Theory]
    [InlineData("history.back();", "", "/c", "/b")]
    [InlineData("history.back();", "location.reload();", "/c", "/b")]
    [InlineData("history.back();", "location.href = 'javascript:void 0';", "/c", "/b")]
    [InlineData("navigation.traverseTo(navigation.entries()[1].key); navigation.traverseTo(navigation.entries()[0].key);", "stop();", "/c", "/b")]
    [InlineData("history.back();", "history.pushState(null, '', '#1');", "/c#1", "/c")]
    [InlineData("history.back();", "history.replaceState(null, '', '#1');", "/c#1", "/b")]
    public void Traversal_EndsWithoutDocument_KeepsTheEntryOfTheActiveDocument(string traversal, string action, string expectedUrl, string expectedPreviousUrl)
    {
        var hangs = false;
        var response = new TaskCompletionSource<DocumentResource?>();
        var loader = new DelegateDocumentLoader(async (url, cancellationToken) =>
            hangs ? await response.Task.WaitAsync(cancellationToken) : new DocumentResource("<title>" + url + "</title>"));
        using var engine = TestScriptEngines.CreateDisposable();
        using var context = new BrowsingContext(new BrowsingContextOptions { DocumentLoader = loader, BackForwardCacheSize = 0, ScriptEngine = engine });
        foreach (var name in new[] { "a", "b", "c" })
        {
            context.Navigate("https://example.com/" + name);
            context.EventLoop.RunUntilIdle();
        }

        hangs = true;
        TestScriptEngines.Evaluate(engine, context.Window, traversal);
        context.EventLoop.RunUntilIdle();
        Assert.True(context.IsNavigating);
        TestScriptEngines.Evaluate(engine, context.Window, action);
        context.EventLoop.RunUntilIdle();

        // A response without content
        response.SetResult(new DocumentResource("") { StatusCode = 204 });
        context.EventLoop.RunUntilIdle();
        Assert.False(context.IsNavigating);
        Assert.Equal("https://example.com" + expectedUrl, context.Document.Url);

        hangs = false;
        context.Window.History.Back();
        context.EventLoop.RunUntilIdle();
        Assert.Equal("https://example.com" + expectedPreviousUrl, context.Document.Url);
        context.Window.Location.Assign("https://example.com/d");
        context.EventLoop.RunUntilIdle();
        Assert.Equal("https://example.com/d", context.Document.Url);
    }

    // https://html.spec.whatwg.org/multipage/browsing-the-web.html#sync-navigations-jump-queue: the entries that the page adds
    // or replaces before the document of a traversal is loaded belong to the active document
    [Theory]
    [InlineData("history.replaceState(null, '', '#1');", "/a /b /c#1", 1)]
    [InlineData("location.replace('#1');", "/a /b /c#1", 1)]
    [InlineData("history.pushState(null, '', '#1');", "/a /b /c /c#1", 1)]
    [InlineData("location.hash = '#1';", "/a /b /c /c#1", 1)]
    public void Traversal_SameDocumentNavigationsBeforeTheDocumentIsLoaded(string action, string expectedEntries, int expectedIndex)
    {
        // The task queued by the page runs after the traversal starts, and before (or after) the one that loads the document
        foreach (var backForwardCacheSize in new[] { 0, 5 })
        {
            foreach (var isLoading in new[] { false, true })
            {
                var response = new TaskCompletionSource();
                var waits = false;
                var loader = new DelegateDocumentLoader(async (url, cancellationToken) =>
                {
                    if (waits)
                    {
                        await response.Task;
                    }

                    return new DocumentResource("<title>" + url + "</title>");
                });
                using var engine = TestScriptEngines.CreateDisposable();
                using var context = new BrowsingContext(new BrowsingContextOptions { DocumentLoader = loader, BackForwardCacheSize = backForwardCacheSize, ScriptEngine = engine });
                foreach (var name in new[] { "a", "b", "c" })
                {
                    context.Navigate("https://example.com/" + name);
                    context.EventLoop.RunUntilIdle();
                }

                waits = isLoading && backForwardCacheSize == 0;
                TestScriptEngines.Evaluate(engine, context.Window, "history.back();" + (waits ? "" : "setTimeout(() => { " + action + " }, 0);"));
                context.EventLoop.RunUntilIdle();
                if (waits)
                {
                    TestScriptEngines.Evaluate(engine, context.Window, action);
                    context.EventLoop.RunUntilIdle();
                    response.SetResult();
                    context.EventLoop.RunUntilIdle();
                }

                Assert.Equal("https://example.com/b", context.Document.Url);
                Assert.Equal(expectedEntries, string.Join(' ', context.Window.Navigation.Entries().Select(entry => entry.Url!.Replace("https://example.com", "", StringComparison.Ordinal))));
                Assert.Equal(expectedIndex, (int)context.Window.Navigation.CurrentEntry!.Index);
                context.Window.History.Back();
                context.EventLoop.RunUntilIdle();
                Assert.Equal("https://example.com/a", context.Document.Url);
            }
        }
    }

    // The last events of a document cannot stop the traversal that replaces it: its step is not restored
    [Theory]
    [InlineData("pagehide")]
    [InlineData("pageswap")]
    [InlineData("visibilitychange")]
    public void Traversal_StopInTheLastEventsOfTheDocument_DoesNotRestoreItsStep(string eventName)
    {
        foreach (var backForwardCacheSize in new[] { 0, 5 })
        {
            var loader = new DelegateDocumentLoader((url, _) => ValueTask.FromResult<DocumentResource?>(new DocumentResource("<title>" + url + "</title>")));
            using var engine = TestScriptEngines.CreateDisposable();
            using var context = new BrowsingContext(new BrowsingContextOptions { DocumentLoader = loader, BackForwardCacheSize = backForwardCacheSize, ScriptEngine = engine });
            foreach (var name in new[] { "a", "b", "c" })
            {
                context.Navigate("https://example.com/" + name);
                context.EventLoop.RunUntilIdle();
            }

            TestScriptEngines.Evaluate(engine, context.Window, "addEventListener('" + eventName + "', () => window.stop(), true); history.back();");
            context.EventLoop.RunUntilIdle();
            Assert.Equal("https://example.com/b", context.Document.Url);

            context.Window.Location.Assign("https://example.com/d");
            context.EventLoop.RunUntilIdle();
            Assert.Equal(3u, context.Window.History.Length);
            context.Window.History.Back();
            context.EventLoop.RunUntilIdle();
            Assert.Equal("https://example.com/b", context.Document.Url);
        }
    }

    // A reload that ends without document does not prevent the next navigations of the page
    [Fact]
    public void Reload_RedirectedToAnExternalScheme_LetsThePageNavigate()
    {
        var isRedirected = false;
        var loader = new DelegateDocumentLoader((url, _) => ValueTask.FromResult<DocumentResource?>(isRedirected && url.EndsWith("/a", StringComparison.Ordinal)
            ? new DocumentResource("") { StatusCode = 302, Headers = [new("Location", "mailto:a@example.com")] }
            : new DocumentResource("<title>" + url + "</title>")));
        using var context = new BrowsingContext(new BrowsingContextOptions { DocumentLoader = loader });
        context.Navigate("https://example.com/a");
        context.EventLoop.RunUntilIdle();
        isRedirected = true;
        context.Window.Location.Reload();
        context.EventLoop.RunUntilIdle();
        context.Window.Location.Assign("https://example.com/b");
        context.EventLoop.RunUntilIdle();

        Assert.Equal("https://example.com/b", context.Document.Url);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Stop_OngoingTraversal_KeepsTheEntryOfTheActiveDocument(bool isStoppedByThePage)
    {
        var hangs = false;
        var loader = new DelegateDocumentLoader(async (url, cancellationToken) =>
        {
            if (hangs)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }

            return new DocumentResource("<title>" + url + "</title>");
        });
        using var context = new BrowsingContext(new BrowsingContextOptions { DocumentLoader = loader, BackForwardCacheSize = 0 });
        foreach (var name in new[] { "a", "b", "c" })
        {
            context.Navigate("https://example.com/" + name);
            context.EventLoop.RunUntilIdle();
        }

        hangs = true;
        context.Window.History.Go(-2);
        context.EventLoop.RunUntilIdle();
        Assert.True(context.IsNavigating);
        if (isStoppedByThePage)
        {
            context.Window.Stop();
        }
        else
        {
            context.StopOngoingNavigation();
        }

        context.EventLoop.RunUntilIdle();
        Assert.False(context.IsNavigating);
        Assert.Equal("https://example.com/c", context.Document.Url);

        hangs = false;
        context.Window.History.Back();
        context.EventLoop.RunUntilIdle();
        Assert.Equal("https://example.com/b", context.Document.Url);
        Assert.Equal(3u, context.Window.History.Length);
    }

    [Fact]
    public void Reload_KeepsTheReferrerOfTheDocument()
    {
        // The referrer policy of the reloaded document does not apply to the request of the reload: it is the one of the
        // request that first fetched the document
        var loader = new DelegateDocumentLoader((url, _) => ValueTask.FromResult<DocumentResource?>(new DocumentResource(url.EndsWith("/b", StringComparison.Ordinal) ? "<meta name=referrer content=no-referrer>" : "<a href='https://other.example/b'>b</a>")));
        using var context = new BrowsingContext(new BrowsingContextOptions { DocumentLoader = loader });
        context.Navigate("https://example.com/a");
        context.EventLoop.RunUntilIdle();
        ((HtmlElement)context.Document.QuerySelector("a")!).Click();
        context.EventLoop.RunUntilIdle();
        Assert.Equal("https://other.example/b", context.Document.Url);
        Assert.Equal("https://example.com/", context.Document.Referrer);

        context.Document.DefaultView!.Location.Reload();
        context.EventLoop.RunUntilIdle();

        var reload = loader.Requests[^1];
        Assert.Equal("https://other.example/b", reload.Url);
        Assert.Equal("https://example.com/", reload.Referrer);
        Assert.Equal("https://example.com/", context.Document.Referrer);
    }

    [Fact]
    public void Reload_OfADocumentLoadedWithoutReferrer_SendsNoReferrer()
    {
        var loader = new DelegateDocumentLoader((_, _) => ValueTask.FromResult<DocumentResource?>(new DocumentResource("<p>")));
        using var context = new BrowsingContext(new BrowsingContextOptions { DocumentLoader = loader });
        context.Navigate("https://example.com/");
        context.EventLoop.RunUntilIdle();

        context.Document.DefaultView!.Location.Reload();
        context.EventLoop.RunUntilIdle();

        Assert.Equal(2, loader.Requests.Count);
        Assert.Null(loader.Requests[1].Referrer);
        Assert.Equal("", context.Document.Referrer);
    }

    [Theory]
    [InlineData(ScrollRestoration.Auto, 100)]
    [InlineData(ScrollRestoration.Manual, 0)]
    public void Reload_RestoresTheScrollPositionInsteadOfScrollingToTheFragment(ScrollRestoration scrollRestoration, double expectedScrollY)
    {
        var loader = new DelegateDocumentLoader((_, _) => ValueTask.FromResult<DocumentResource?>(new DocumentResource("<body style='margin:0'><div style='height:2000px'></div><div id=a style='height:10px'></div><div style='height:2000px'></div>")));
        using var context = new BrowsingContext(new BrowsingContextOptions { DocumentLoader = loader });
        context.Navigate("https://example.com/#a");
        context.EventLoop.RunUntilIdle();
        var window = context.Document.DefaultView!;
        Assert.Equal(2000, window.ScrollY);

        _ = window.ScrollTo(0, 100);
        window.History.ScrollRestoration = scrollRestoration;
        context.Reload();
        context.EventLoop.RunUntilIdle();

        var reloadedWindow = context.Document.DefaultView!;
        Assert.Equal(expectedScrollY, reloadedWindow.ScrollY);
        Assert.Equal(scrollRestoration, reloadedWindow.History.ScrollRestoration);
        Assert.Same(context.Document.GetElementById("a"), context.Document.QuerySelector(":target"));
    }

    [Fact]
    public void IsNavigating_IsTrueUntilTheNavigationEnds()
    {
        var loader = new DelegateDocumentLoader((url, _) => ValueTask.FromResult<DocumentResource?>(url.EndsWith("/empty", StringComparison.Ordinal) ? new DocumentResource("") { StatusCode = 204 } : new DocumentResource("<p>x")));
        using var context = new BrowsingContext(new BrowsingContextOptions { DocumentLoader = loader });
        Assert.False(context.IsNavigating);

        context.Navigate("https://example.com/");
        Assert.True(context.IsNavigating);
        context.EventLoop.RunUntilIdle();
        Assert.False(context.IsNavigating);
        Assert.Equal("https://example.com/", context.Document.Url);

        context.Navigate("https://example.com/empty");
        Assert.True(context.IsNavigating);
        context.EventLoop.RunUntilIdle();
        Assert.False(context.IsNavigating);
        Assert.Equal("https://example.com/", context.Document.Url);
    }

    [Fact]
    public void Languages_AreTheLanguagesOfTheNavigatorAndOfTheRequests()
    {
        var loader = new DelegateDocumentLoader((_, _) => ValueTask.FromResult<DocumentResource?>(new DocumentResource("<p>x")));
        using var context = new BrowsingContext(new BrowsingContextOptions { DocumentLoader = loader, Languages = ["fr-FR", "fr", "en"] });
        context.Navigate("https://example.com/");
        context.EventLoop.RunUntilIdle();

        var navigator = context.Window.Navigator;
        Assert.Equal("fr-FR", navigator.Language);
        Assert.Equal(["fr-FR", "fr", "en"], navigator.Languages);
        Assert.Contains(new KeyValuePair<string, string>("Accept-Language", "fr-FR,fr;q=0.9,en;q=0.8"), loader.LastRequest!.Headers);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WebDriver_IsTheWebDriverActiveFlag(bool isActive)
    {
        using var context = new BrowsingContext(new BrowsingContextOptions { IsWebDriverActive = isActive });
        Assert.Equal(isActive, context.Window.Navigator.WebDriver);
    }

    [Fact]
    public void Languages_DefaultLanguages()
    {
        using var context = new BrowsingContext();

        Assert.Equal("en-US", context.Window.Navigator.Language);
        Assert.Equal(["en-US", "en"], context.Window.Navigator.Languages);
    }

    [Fact]
    public void DocumentRequest_BrowsingContext_IsTheBrowsingContextOfTheRequest()
    {
        var loader = new DelegateDocumentLoader((url, _) => ValueTask.FromResult<DocumentResource?>(new DocumentResource(url.EndsWith("/child", StringComparison.Ordinal) ? "<p>child" : "<iframe src=child></iframe><img src=image.png>")));
        using var context = new BrowsingContext(new BrowsingContextOptions { DocumentLoader = loader });
        context.Navigate("https://example.com/");
        context.EventLoop.RunUntilIdle();
        var frame = context.Children[0];

        var requests = loader.Requests.Select(request => (request.Url, request.Mode, request.BrowsingContext)).ToList();
        Assert.Contains(("https://example.com/", RequestMode.Navigate, context), requests);
        Assert.Contains(("https://example.com/child", RequestMode.Navigate, frame), requests);
        Assert.Contains(("https://example.com/image.png", RequestMode.NoCors, context), requests);
    }

    [Fact]
    public void IsNetworkErrorDocument_IsTrueForTheDocumentOfAFailedNavigation()
    {
        var loader = new DelegateDocumentLoader((url, _) => ValueTask.FromResult<DocumentResource?>(url.EndsWith("/ok", StringComparison.Ordinal) ? new DocumentResource("<p>ok") : null));
        using var context = new BrowsingContext(new BrowsingContextOptions { DocumentLoader = loader });

        context.Navigate("https://example.com/ok");
        context.EventLoop.RunUntilIdle();
        Assert.False(context.Document.IsNetworkErrorDocument);

        context.Navigate("https://example.com/error");
        context.EventLoop.RunUntilIdle();
        Assert.True(context.Document.IsNetworkErrorDocument);
    }

    [Fact]
    public void RequestStorageAccess_GivesTheBlockedUnpartitionedCookiesToACrossSiteIframe()
    {
        var cookies = new CookieJar { BlockThirdPartyCookies = true };
        cookies.SetCookie("https://other.example/", "id=42; Path=/; Secure; SameSite=None");
        var permissions = new PermissionStore();
        permissions.SetState("storage-access", PermissionState.Granted);
        var loader = new DelegateDocumentLoader((url, _) => ValueTask.FromResult<DocumentResource?>(new DocumentResource("<p>frame</p>")));
        using var context = new BrowsingContext(new BrowsingContextOptions { DocumentLoader = loader, CookieJar = cookies, Permissions = permissions });

        var top = Load(context, "<iframe src='https://other.example/frame.html'></iframe>");
        var frame = ((HtmlIFrameElement)top.QuerySelector("iframe")!).ContentNavigable!.Document;
        var frameRequest = loader.Requests.Single(request => request.Url == "https://other.example/frame.html");
        Assert.Null(frameRequest.GetCookieHeader());

        // The permission is granted, but the request of the frame does not use it
        Assert.Equal("inactive", HeaderList.Get(frameRequest.Headers, "Sec-Fetch-Storage-Access"));
        Assert.Equal("", frame.Cookie);
        Assert.False(RunToCompletion(context, frame.HasStorageAccess()));

        var request = frame.RequestStorageAccess();
        context.EventLoop.RunUntilIdle();
        Assert.True(request.IsCompletedSuccessfully);
        Assert.True(RunToCompletion(context, frame.HasStorageAccess()));
        Assert.Equal("id=42", frame.Cookie);

        // The top-level document is not affected, and the other frames do not have storage access
        Assert.True(RunToCompletion(context, top.HasStorageAccess()));
        static bool RunToCompletion(BrowsingContext context, Task<bool> task)
        {
            context.EventLoop.RunUntilIdle();
            Assert.True(task.IsCompletedSuccessfully);
            return task.Result;
        }
    }

    [Fact]
    public async Task RequestStorageAccess_WithTypes_GivesTheUnpartitionedStorageToACrossSiteIframe()
    {
        var loader = new DelegateDocumentLoader((url, _) => ValueTask.FromResult<DocumentResource?>(new DocumentResource("<p>frame</p>")));
        var permissions = new PermissionStore();
        permissions.SetState("storage-access", PermissionState.Granted);
        using var context = new BrowsingContext(new BrowsingContextOptions { DocumentLoader = loader, Permissions = permissions });
        var top = Load(context, "<iframe src='https://other.example/frame.html'></iframe>");
        var frame = ((HtmlIFrameElement)top.QuerySelector("iframe")!).ContentNavigable!.Document;

        #region WebPlatform_StorageAccessHandle
        // A frame of https://other.example in a page of another site: window.localStorage is partitioned by the top-level site
        frame.DefaultView!.LocalStorage.SetItem("partitioned", "1");

        // The handle gives the storage of https://other.example when it is not embedded by another site
        var request = frame.RequestStorageAccess(new StorageAccessTypes { LocalStorage = true, IndexedDB = true });
        context.EventLoop.RunUntilIdle();
        var handle = await request;
        handle.LocalStorage.SetItem("unpartitioned", "2");
        Assert.Null(handle.LocalStorage.GetItem("partitioned"));
        Assert.Null(frame.DefaultView.LocalStorage.GetItem("unpartitioned"));

        // The members that were not requested throw an InvalidStateError
        Assert.Equal("InvalidStateError", Assert.Throws<DomException>(() => handle.SessionStorage).Name);
        #endregion

        // The request is not the request of the unpartitioned cookies, and a request without type is rejected
        Assert.False(frame.EnvironmentHasStorageAccess);
        var empty = frame.RequestStorageAccess(new StorageAccessTypes());
        context.EventLoop.RunUntilIdle();
        Assert.Equal("InvalidStateError", Assert.IsType<DomException>(empty.Exception?.InnerException).Name);
    }

    [Fact]
    public void CookieStoreSet_IsRejectedForABlockedUnpartitionedCookieOfACrossSiteIframe()
    {
        var cookies = new CookieJar { BlockThirdPartyCookies = true };
        var loader = new DelegateDocumentLoader((url, _) => ValueTask.FromResult<DocumentResource?>(new DocumentResource("<p>frame</p>")));
        using var context = new BrowsingContext(new BrowsingContextOptions { DocumentLoader = loader, CookieJar = cookies });

        var top = Load(context, "<iframe src='https://other.example/frame.html'></iframe>");
        var frame = ((HtmlIFrameElement)top.QuerySelector("iframe")!).ContentNavigable!.Document;
        var cookieStore = frame.DefaultView!.CookieStore;

        var unpartitioned = cookieStore.Set(new CookieInit { Name = "a", Value = "1", SameSite = CookieSameSite.None });
        var partitioned = cookieStore.Set(new CookieInit { Name = "b", Value = "2", SameSite = CookieSameSite.None, Partitioned = true });
        context.EventLoop.RunUntilIdle();

        Assert.IsType<TypeErrorException>(unpartitioned.Exception?.InnerException);
        Assert.True(partitioned.IsCompletedSuccessfully);
        Assert.Equal("b=2", frame.Cookie);
    }

    [Fact]
    public void RequestStorageAccess_IsRejectedWithoutUserActivationWhenThePermissionIsNotGranted()
    {
        var cookies = new CookieJar();
        cookies.SetThirdPartyCookieAccess("https://example.com/", "https://other.example/", blocked: true);
        var loader = new DelegateDocumentLoader((url, _) => ValueTask.FromResult<DocumentResource?>(new DocumentResource("<p>frame</p>")));
        using var context = new BrowsingContext(new BrowsingContextOptions { DocumentLoader = loader, CookieJar = cookies });

        var top = Load(context, "<iframe src='https://other.example/frame.html'></iframe>");
        var frame = ((HtmlIFrameElement)top.QuerySelector("iframe")!).ContentNavigable!.Document;
        var request = frame.RequestStorageAccess();
        context.EventLoop.RunUntilIdle();
        var exception = Assert.IsType<DomException>(request.Exception?.InnerException);
        Assert.Equal("NotAllowedError", exception.Name);

        // A document that is not fully active rejects with an InvalidStateError
        var detached = HtmlDocumentParser.ParseDocument("<p>x</p>");
        Assert.Equal("InvalidStateError", Assert.IsType<DomException>(detached.RequestStorageAccess().Exception?.InnerException).Name);
    }

    [Fact]
    public async Task StorageAccess_CrossSiteIframeHasStorageAccessWhenThirdPartyCookiesAreNotBlocked()
    {
        var loader = new DelegateDocumentLoader((url, _) => ValueTask.FromResult<DocumentResource?>(new DocumentResource("<p>frame</p>")));
        using var context = new BrowsingContext(new BrowsingContextOptions { DocumentLoader = loader, CookieJar = new CookieJar() });

        var top = Load(context, "<iframe src='https://other.example/frame.html'></iframe><iframe src='https://www.example.com/frame.html'></iframe>");
        Assert.Equal("active", HeaderList.Get(loader.Requests.Single(request => request.Url == "https://other.example/frame.html").Headers, "Sec-Fetch-Storage-Access"));

        // A same-site request does not send the header
        Assert.Null(HeaderList.Get(loader.Requests.Single(request => request.Url == "https://www.example.com/frame.html").Headers, "Sec-Fetch-Storage-Access"));

        var frame = ((HtmlIFrameElement)top.QuerySelector("iframe")!).ContentNavigable!.Document;
        var hasStorageAccess = frame.HasStorageAccess();
        context.EventLoop.RunUntilIdle();
        Assert.True(hasStorageAccess.IsCompleted);
        Assert.True(await hasStorageAccess);
    }

    [Fact]
    public void Documentation_NavigateToAResource()
    {
        #region WebPlatform_NavigateToResource
        using var context = new BrowsingContext();

        // The callback returns the response, as a DocumentLoader would: here, an XML document
        var document = context.Navigate("https://example.com/feed.xml", url => new DocumentResource("<feed><title>News</title></feed>")
        {
            Headers = [new("Content-Type", "application/xml")],
        });

        Assert.Equal("application/xml", document.ContentType);
        Assert.Equal("https://example.com/feed.xml", document.Url);
        Assert.Equal("News", document.QuerySelector("title")!.TextContent);
        #endregion
    }

    [Fact]
    public async Task Documentation_InMemoryLoader()
    {
        #region WebPlatform_UseInMemoryLoader
        var loader = new InMemoryLoader(new Dictionary<string, (string Content, string ContentType)>(StringComparer.Ordinal)
        {
            ["https://example.com/"] = ("<link rel=stylesheet href=site.css><h1>Home</h1><iframe src=/frame.html#intro></iframe>", "text/html"),
            ["https://example.com/site.css"] = ("h1 { color: green }", "text/css"),
            ["https://example.com/frame.html"] = ("<p>Inside the frame</p>", "text/html"),
        });

        using var context = new BrowsingContext(new BrowsingContextOptions { DocumentLoader = loader });
        context.Navigate("https://example.com/");
        await context.EventLoop.RunUntilIdleAsync(); // the document, its style sheet, the iframe and its document

        var document = context.Document;
        Assert.Equal("rgb(0, 128, 0)", context.Window.GetComputedStyle(document.QuerySelector("h1")!).Color);
        var frame = (HtmlIFrameElement)document.QuerySelector("iframe")!;
        Assert.Equal("Inside the frame", frame.ContentDocument!.Body!.TextContent);
        #endregion
    }

    [Fact]
    public async Task Documentation_XmlDocumentWithXsltStylesheet()
    {
        #region WebPlatform_XsltStylesheetProcessingInstruction
        var loader = new InMemoryLoader(new Dictionary<string, (string Content, string ContentType)>(StringComparer.Ordinal)
        {
            ["https://example.com/feed.xml"] = ("""
                <?xml-stylesheet type="text/xsl" href="feed.xsl"?>
                <feed><title>News</title><entry>First</entry><entry>Second</entry></feed>
                """, "application/xml"),
            ["https://example.com/feed.xsl"] = ("""
                <xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
                  <xsl:template match="/feed">
                    <html><body><h1><xsl:value-of select="title"/></h1><xsl:apply-templates select="entry"/></body></html>
                  </xsl:template>
                  <xsl:template match="entry"><p><xsl:value-of select="."/></p></xsl:template>
                </xsl:stylesheet>
                """, "text/xsl"),
        });

        using var context = new BrowsingContext(new BrowsingContextOptions { DocumentLoader = loader });
        context.Navigate("https://example.com/feed.xml");
        await context.EventLoop.RunUntilIdleAsync(); // the XML document, its stylesheet, then the result of the transformation

        // The result of the transformation replaces the XML document: an HTML document, in quirks mode without doctype
        var document = context.Document;
        Assert.Equal("text/html", document.ContentType);
        Assert.Equal("BackCompat", document.CompatMode);
        Assert.Equal("News", document.QuerySelector("h1")!.TextContent);
        Assert.Equal(2u, document.QuerySelectorAll("p").Length);
        #endregion
    }

    [Fact]
    public void XmlDocument_XsltStylesheet_ReplacesTheHistoryEntry()
    {
        var loader = new DelegateDocumentLoader((url, _) => ValueTask.FromResult<DocumentResource?>(url switch
        {
            "https://example.com/style.xsl" => new DocumentResource("""<xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform"><xsl:output method="text"/><xsl:template match="/">text: <xsl:value-of select="."/></xsl:template></xsl:stylesheet>""") { Headers = [new("Content-Type", "text/xsl")] },
            "https://other.example/style.xsl" => new DocumentResource("""<xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform"><xsl:template match="/"><r/></xsl:template></xsl:stylesheet>""") { Headers = [new("Content-Type", "text/xsl")] },
            _ => null,
        }));
        using var context = new BrowsingContext(new BrowsingContextOptions { DocumentLoader = loader });
        context.Navigate("https://example.com/", _ => "<p>start</p>");
        context.Navigate("https://example.com/doc.xml", _ => new DocumentResource("""<?xml-stylesheet type="text/xsl" href="style.xsl"?><root>a</root>""") { Headers = [new("Content-Type", "application/xml")] });
        context.EventLoop.RunUntilIdle();

        // The text output method: a text document
        Assert.Equal("text/plain", context.Document.ContentType);
        Assert.Equal("text: a", context.Document.QuerySelector("pre")!.TextContent);
        Assert.Equal(2u, context.Window.History.Length);
        Assert.Equal("xslt", HeaderList.Get(loader.LastRequest!.Headers, "Sec-Fetch-Dest"));

        // A cross-origin stylesheet is not loaded: the document is the XML document
        context.Navigate("https://example.com/cross.xml", _ => new DocumentResource("""<?xml-stylesheet type="text/xsl" href="https://other.example/style.xsl"?><root>a</root>""") { Headers = [new("Content-Type", "application/xml")] });
        context.EventLoop.RunUntilIdle();
        Assert.Equal("root", context.Document.DocumentElement!.LocalName);
    }

    // The synchronous loads of the stylesheets end with the timeout of the transformation
    [Fact(Timeout = 60_000)]
    public async Task XmlDocument_XsltStylesheetIncludeThatDoesNotComplete_FailsAfterTheTimeout()
    {
        await Task.Yield();
        var loader = new DelegateDocumentLoader(async (url, cancellationToken) =>
        {
            if (url == "https://example.com/style.xsl")
                return new DocumentResource("""<xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform"><xsl:include href="slow.xsl"/><xsl:template match="/"><r/></xsl:template></xsl:stylesheet>""") { Headers = [new("Content-Type", "text/xsl")] };

            await Task.Delay(Timeout.Infinite, cancellationToken);
            return null;
        });
        var messages = new List<string>();
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            DocumentLoader = loader,
            Xslt = new XsltOptions { Timeout = TimeSpan.FromMilliseconds(200) },
            ConsoleMessage = (_, message) => messages.Add(message.Text),
        });
        context.Navigate("https://example.com/doc.xml", _ => new DocumentResource("""<?xml-stylesheet type="text/xsl" href="style.xsl"?><root>a</root>""") { Headers = [new("Content-Type", "application/xml")] });
        context.EventLoop.RunUntilIdle();
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        Assert.Equal("root", context.Document.DocumentElement!.LocalName);
        Assert.Contains(messages, message => message.StartsWith("XSLT transformation failed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Documentation_XsltLimits()
    {
        #region WebPlatform_XsltLimits
        var loader = new InMemoryLoader(new Dictionary<string, (string Content, string ContentType)>(StringComparer.Ordinal)
        {
            ["https://example.com/doc.xml"] = ("""<?xml-stylesheet type="text/xsl" href="slow.xsl"?><root>a</root>""", "application/xml"),

            // Two recursive calls with a counter of 40: about 10^12 calls
            ["https://example.com/slow.xsl"] = ("""
                <xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
                  <xsl:template match="/"><xsl:call-template name="t"><xsl:with-param name="n" select="40"/></xsl:call-template></xsl:template>
                  <xsl:template name="t">
                    <xsl:param name="n"/>
                    <xsl:if test="$n &gt; 0">
                      <xsl:call-template name="t"><xsl:with-param name="n" select="$n - 1"/></xsl:call-template>
                      <xsl:call-template name="t"><xsl:with-param name="n" select="$n - 1"/></xsl:call-template>
                    </xsl:if>
                  </xsl:template>
                </xsl:stylesheet>
                """, "text/xsl"),
        });

        var messages = new List<string>();
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            DocumentLoader = loader,
            Xslt = new XsltOptions
            {
                MaxSteps = 1_000_000,         // instructions, expressions, patterns and copied nodes
                MaxOutputNodes = 100_000,     // nodes of the result and of the variables
                MaxCharacters = 10_000_000,   // characters of the strings and of the text
                Timeout = TimeSpan.FromSeconds(2),
            },
            ConsoleMessage = (_, message) => messages.Add(message.Text),
        });
        context.Navigate("https://example.com/doc.xml");
        await context.EventLoop.RunUntilIdleAsync();

        // The transformation fails: the XML document is shown, and the error is reported to the console
        Assert.Equal("application/xml", context.Document.ContentType);
        Assert.Equal("root", context.Document.DocumentElement!.LocalName);
        Assert.Contains(messages, message => message.StartsWith("XSLT transformation failed", StringComparison.Ordinal));
        #endregion
    }

    [Fact]
    public async Task Documentation_Downloads()
    {
        #region WebPlatform_Downloads
        var loader = new InMemoryLoader(new Dictionary<string, (string Content, string ContentType)>(StringComparer.Ordinal)
        {
            ["https://example.com/"] = ("<a href=/export.csv download=report.csv>Export</a>", "text/html"),
            ["https://example.com/export.csv"] = ("id,name\n1,Ada\n", "text/csv"),
            ["https://example.com/archive.bin"] = ("binary", "application/octet-stream"),
        });

        var downloads = new List<string>();
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            DocumentLoader = loader,

            // The callback saves the response: Filename is the download attribute of the hyperlink, or null for a navigation
            DownloadStarted = (_, download) => downloads.Add($"{download.Url} {download.Filename ?? "(navigation)"}: {download.Resource.Content}"),
        });
        context.Navigate("https://example.com/");
        await context.EventLoop.RunUntilIdleAsync();
        var page = context.Document;

        ((HtmlElement)page.QuerySelector("a")!).Click(); // a hyperlink with a download attribute
        context.Window.Location.Assign("/archive.bin");   // a response that is not displayed (application/octet-stream)
        await context.EventLoop.RunUntilIdleAsync();

        Assert.Same(page, context.Document); // the page stays
        Assert.Equal(["https://example.com/export.csv report.csv: id,name\n1,Ada\n", "https://example.com/archive.bin (navigation): binary"], downloads);
        #endregion
    }

    #region WebPlatform_InMemoryLoader
    /// <summary>Serves the documents and the resources from memory, by absolute URL without fragment.</summary>
    private sealed class InMemoryLoader(IReadOnlyDictionary<string, (string Content, string ContentType)> files) : DocumentLoader
    {
        public override ValueTask<DocumentResource?> LoadAsync(DocumentRequest request, CancellationToken cancellationToken)
        {
            // The URL keeps its fragment (e.g. "frame.html#intro", "icons.svg#home"), which is not sent over HTTP
            var url = request.Url.Split('#', 2)[0];
            if (!files.TryGetValue(url, out var file))
                return ValueTask.FromResult<DocumentResource?>(new DocumentResource("Not found") { StatusCode = 404 });

            return ValueTask.FromResult<DocumentResource?>(new DocumentResource(file.Content)
            {
                Headers = [new("Content-Type", file.ContentType)],
            });
        }
    }
    #endregion
}
