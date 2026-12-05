---
title: Telemetry
description: Trace the parsing, the scripts, the rendering updates, the layouts, the paintings, the rasterizations and the fetches, and measure the tasks of the event loops.
---

The engine creates activities from the `Meziantou.Framework.WebPlatform` activity source, and records metrics on the
`Meziantou.Framework.WebPlatform` meter. Listen to them with OpenTelemetry, an `ActivityListener` or a `MeterListener`
to find out where a page spends its time.

<!-- ref:../../tests/Meziantou.Framework.WebPlatform.Tests/Dom/BrowsingContextTests.cs;region=WebPlatform_Telemetry;format=md-fenced-code-block;dedent=true -->
```csharp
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
```
<!-- endref -->

Only the coarse steps of the pipeline are traced: the work done for each node, box or CSS rule is not, so the
telemetry does not slow it down. Nothing is measured while nobody listens. Use a profiler to look inside a step.

The durations are measured with the system clock, never with the
[TimeProvider](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.TimeProvider) of the browsing context:
listening does not change the time the pages see.

## Activities

| Operation name | Tags |
| --- | --- |
| `webplatform.parse` | `webplatform.document.type` (`html` or `xml`), `webplatform.parse.input_length` (the number of characters) |
| `webplatform.script` | `webplatform.script.type` (`classic` or `module`), `url.full` |
| `webplatform.rendering_update` | |
| `webplatform.layout` | `webplatform.layout.in_rendering_update`, `webplatform.layout.box_tree`, `webplatform.layout.passes`, `webplatform.layout.cache_hits` |
| `webplatform.paint` | `webplatform.paint.kind` (`viewport`, `full_page` or `capture`), `webplatform.paint.display_list_items` |
| `webplatform.raster` | `webplatform.raster.target` (`screenshot` or `surface`), `webplatform.raster.pixels`, `webplatform.raster.display_list_items` |
| `webplatform.fetch` | `http.request.method`, `url.scheme`, `url.full`, `webplatform.fetch.destination`, `http.response.status_code`, `webplatform.fetch.cache_state` |

- `webplatform.parse` traces the documents parsed by `HtmlDocumentParser` and `XmlDocumentParser`, until the parser
  finishes or waits for a script. The documents loaded by a navigation are parsed as their bytes arrive: they are not
  traced.
- `webplatform.script` traces the classic and module scripts of the documents, the workers and the worklets, and the
  microtask checkpoint that follows them. The layouts a script forces and the fetches it starts are its children. `url.full`
  is the URL of the script (the URL of its document for an inline script), for the `http:`, `https:` and `file:` URLs only.
  The status is `Error` when the script throws an exception (it is reported to the page as well).
- `webplatform.rendering_update` traces the rendering updates of the event loop: the animation frame callbacks, the
  styles, the layouts and the observers. The layouts and the fetches started meanwhile are its children.
- `webplatform.layout.in_rendering_update` is `false` for a layout that a script or your code forces outside a rendering
  update, for example by reading the geometry of an element. Forced layouts are a common cause of slow pages.
- `webplatform.layout.box_tree` is `build` when the box tree is built again, `patch` when only the boxes of the elements
  that changed are built again, and `reuse` when the styles did not change.
- `webplatform.layout.passes` counts the layout passes: a pass is run again when the scrollbars that appear change the
  sizes. `webplatform.layout.cache_hits` counts the boxes whose previous layout is reused.
- `webplatform.raster` traces the rasterizations of `Meziantou.Framework.WebPlatform.Imaging`: the display list of a
  screenshot drawn into its pixels, or the display list of a canvas layer, an SVG image or a view transition drawn on a
  surface. `webplatform.raster.pixels` is the number of pixels of the target.
- `url.full` is set for the `http:`, `https:` and `file:` URLs only (a `data:` URL contains its body). The fetch activity
  ends when its response is available, before its body is read.
- `webplatform.fetch.cache_state` is `local` for a response of the HTTP cache, and `validated` for a stored response
  validated by the server.

The status of an activity is `Error` when the operation fails. Its `error.type` tag is the type of the exception, or
`network_error` or `aborted` for a fetch whose response is a network error.

## Metrics

| Name | Type | Unit | Tags |
| --- | --- | --- | --- |
| `meziantou.framework.web_platform.parse.duration` | Histogram | `s` | `webplatform.document.type`, `error.type` |
| `meziantou.framework.web_platform.script.duration` | Histogram | `s` | `webplatform.script.type`, `error.type` |
| `meziantou.framework.web_platform.rendering_update.duration` | Histogram | `s` | |
| `meziantou.framework.web_platform.layout.duration` | Histogram | `s` | `webplatform.layout.in_rendering_update`, `webplatform.layout.box_tree` |
| `meziantou.framework.web_platform.paint.duration` | Histogram | `s` | `webplatform.paint.kind` |
| `meziantou.framework.web_platform.fetch.duration` | Histogram | `s` | `webplatform.fetch.destination`, `webplatform.fetch.cache_state`, `error.type` |
| `meziantou.framework.web_platform.raster.duration` | Histogram | `s` | `webplatform.raster.target`, `error.type` |
| `meziantou.framework.web_platform.event_loop.task.duration` | Histogram | `s` | `webplatform.task.kind` |
| `meziantou.framework.web_platform.event_loop.queued_tasks` | ObservableGauge | `{task}` | |

All the browsing contexts share one meter.

- `meziantou.framework.web_platform.event_loop.task.duration` measures each task of an event loop and the microtask
  checkpoint that follows it. `webplatform.task.kind` is `task`, `scheduler` for the tasks of `scheduler.postTask` and
  `scheduler.yield`, or `idle` for the idle callbacks. A task that runs while another task spins the event loop is part of
  that task. Long tasks block the rendering updates and the input events of the page.
- `meziantou.framework.web_platform.event_loop.queued_tasks` is the number of tasks waiting in all the event loops that
  are not disposed. A timer counts once it is due and moved to the task queue. A number that keeps growing means the
  pages queue tasks faster than the host runs them. There is no activity per task.
- A script that runs while another script runs (e.g. inserted by `document.write`) has its own activity, but its
  duration is part of the duration of the outer script in `meziantou.framework.web_platform.script.duration`.

The [DevTools server](08-DevTools/01-Overview.md#performance-metrics) reports the time each page spends in its tasks, its
scripts and its layouts with `Performance.getMetrics`.
