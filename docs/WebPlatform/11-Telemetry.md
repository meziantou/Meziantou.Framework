---
title: Telemetry
description: Trace the navigations, the parsing, the scripts, the input events, the rendering steps, the images, the fonts, the fetches, the workers, the printing and the DevTools commands, and measure the tasks of the event loops.
---

The engine creates activities from the `Meziantou.Framework.WebPlatform` activity source, and records metrics on the `Meziantou.Framework.WebPlatform` meter. Listen to them with OpenTelemetry, an `ActivityListener` or a `MeterListener` to find out where a page spends its time.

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

Only the coarse steps of the pipeline are traced: the work done for each node, box or CSS rule is not, so the telemetry does not slow it down. Nothing is measured while nobody listens. Use a profiler to look inside a step.

The durations are measured with the system clock, never with the [TimeProvider](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.TimeProvider) of the browsing context: listening does not change the time the pages see.

## Activities

| Operation name | Tags |
| --- | --- |
| `webplatform.navigation` | `url.scheme`, `url.full`, `webplatform.navigation.type` (`push`, `replace` or `traverse`), `webplatform.navigation.top_level`, `webplatform.navigation.outcome` |
| `webplatform.parse` | `webplatform.document.type` (`html` or `xml`), `webplatform.parse.input_length` (the number of characters) |
| `webplatform.script` | `webplatform.script.type` (`classic` or `module`), `url.full` |
| `webplatform.stylesheet.parse` | `webplatform.stylesheet.input_length` (the number of characters), `webplatform.stylesheet.rules` |
| `webplatform.input_event` | `webplatform.event.type`, `webplatform.event.canceled` |
| `webplatform.rendering_update` | |
| `webplatform.layout` | `webplatform.layout.in_rendering_update`, `webplatform.layout.box_tree`, `webplatform.layout.passes`, `webplatform.layout.cache_hits` |
| `webplatform.layout.box_tree` | `webplatform.layout.box_tree` (`build` or `patch`) |
| `webplatform.layout.pass` | `webplatform.layout.cache_hits` |
| `webplatform.paint` | `webplatform.paint.kind` (`viewport`, `full_page` or `capture`), `webplatform.paint.display_list_items` |
| `webplatform.raster` | `webplatform.raster.target` (`screenshot` or `surface`), `webplatform.raster.pixels`, `webplatform.raster.display_list_items` |
| `webplatform.image.decode` | `webplatform.image.format` (a MIME type), `webplatform.image.pixels` |
| `webplatform.image.encode` | `webplatform.image.purpose` (`screenshot` or `canvas`), `webplatform.image.format`, `webplatform.image.pixels` |
| `webplatform.font.load` | `webplatform.font.family`, `webplatform.font.format` |
| `webplatform.font.decode` | `webplatform.font.input_length` (the number of bytes), `webplatform.font.format` (`opentype`, `collection`, `woff` or `woff2`) |
| `webplatform.print` | `webplatform.print.pages` |
| `webplatform.fetch` | `http.request.method`, `url.scheme`, `url.full`, `webplatform.fetch.destination`, `http.response.status_code`, `webplatform.fetch.cache_state` |
| `webplatform.service_worker.fetch_event` | `url.scheme`, `url.full`, `webplatform.fetch.destination`, `webplatform.service_worker.fetch_event.outcome` |
| `webplatform.worker.start` | `webplatform.worker.kind` (`dedicated`, `shared` or `service`), `url.scheme`, `url.full`, `webplatform.worker.outcome` |
| `webplatform.devtools.command` | `webplatform.devtools.method`, `webplatform.devtools.target_session` |

- `webplatform.navigation` traces a navigation to a new document, from its start (`BrowsingContext.Navigate`, a link, a form, `location`, an `iframe`...) to the end of the load event of its document. Its events mark the response (`webplatform.navigation.response`, when the document is created) and `DOMContentLoaded` (`webplatform.navigation.dom_content_loaded`). `webplatform.navigation.outcome` is `completed`, `aborted` (another navigation or `window.stop()` stopped it before its response, another document replaced its document while it was loading, or the browsing context was closed) or `no_document` (e.g. a 204 response). The navigation is not the current activity while the page runs other tasks: only its own steps are its children (its fetch, the parsing of its document, and the scripts that the parser runs). The fragment navigations and the `javascript:` URLs are not traced.
- `webplatform.parse` traces the documents parsed by `HtmlDocumentParser` and `XmlDocumentParser`, and the documents of the navigations whose content is a string, until the parser finishes or waits for a script. A document whose response arrives in chunks (a `DocumentLoader` that streams it) is parsed as its bytes arrive: its parsing is part of the navigation activity.
- `webplatform.script` traces the classic and module scripts of the documents, the workers and the worklets, and the microtask checkpoint that follows them. The layouts a script forces and the fetches it starts are its children. `url.full` is the URL of the script (the URL of its document for an inline script), for the `http:`, `https:` and `file:` URLs only. The status is `Error` when the script throws an exception (it is reported to the page as well).
- `webplatform.stylesheet.parse` traces the parsing of the style sheets: the `style` elements, the linked style sheets, `CSSStyleSheet.replace()`, and the style sheets of the user agent (parsed once per process).
- `webplatform.input_event` traces the dispatch of a trusted event of a user interaction (the event types of the Event Timing API: the clicks, the presses of the mouse, the pointers and the keys, the input, the drag and drop, but not the moves), with its listeners and its default actions (the focus, the text typed, the form submission...). The events fired by `BrowsingContext.Input` and by the DevTools server are trusted. `webplatform.event.canceled` is `true` when a listener called `preventDefault()`. A slow input event is a slow interaction for the user.
- `webplatform.rendering_update` traces the rendering updates of the event loop: the animation frame callbacks, the styles, the layouts and the observers. The layouts and the fetches started meanwhile are its children.
- `webplatform.layout.in_rendering_update` is `false` for a layout that a script or your code forces outside a rendering update, for example by reading the geometry of an element. Forced layouts are a common cause of slow pages.
- `webplatform.layout.box_tree` is `build` when the box tree is built again, `patch` when only the boxes of the elements that changed are built again, and `reuse` when the styles did not change.
- `webplatform.layout.passes` counts the layout passes: a pass is run again when the scrollbars that appear change the sizes. `webplatform.layout.cache_hits` counts the boxes whose previous layout is reused.
- The children of `webplatform.layout` split its duration: `webplatform.layout.box_tree` is the building or the patching of the box tree (the computed styles of the elements whose styles changed, and their boxes), and each `webplatform.layout.pass` is a layout pass. There is no `webplatform.layout.box_tree` activity when the box tree is reused. A slow box tree points to the selectors and the style changes, a slow pass to the layout of the boxes.
- `webplatform.paint` traces the painting of a document into its display list. `webplatform.paint.display_list_items` is the size of the list: for the `viewport` kind, the content outside of the viewport is usually not in it (see [Screenshots](07-Rendering/02-Screenshots.md)).
- `webplatform.raster` traces the rasterizations of `Meziantou.Framework.WebPlatform.Imaging`: the display list of a screenshot drawn into its pixels, or the display list of a canvas layer, an SVG image or a view transition drawn on a surface. `webplatform.raster.pixels` is the number of pixels of the target.
- `webplatform.image.decode` traces the decoding of a frame of an image by `Meziantou.Framework.WebPlatform.Imaging` (the `img` elements, the CSS images, `createImageBitmap`, `ImageDecoder`...). Its status is `Error` (`invalid_image`) when the frame cannot be decoded. `webplatform.image.encode` traces the encoding of the screenshots (`TakeScreenshotAsPng`, `TakeScreenshotAsJpeg`) and of the canvases (`toDataURL`, `toBlob`, `convertToBlob`) into files.
- `webplatform.font.load` traces the load of a web font (an `@font-face` rule used by the page, or `FontFace.load()`), from its start to the first source that is a valid font file. The fetches of its sources and the decoding of the font file are its children. Its status is `Error` when no source is a font, and `error.type` is the name of the `DOMException` of the font face (`NetworkError`). `webplatform.font.decode` traces the decoding and the validation of a font file (also for the `FontFace` objects created from bytes): its status is `Error` (`invalid_font`) when the data is not a valid font file.
- `webplatform.service_worker.fetch_event` traces a fetch event handled by a service worker, a child of the fetch it answers: the start of the service worker when it is not running, the dispatch of the event, and the wait for the response given to `respondWith`. The fetches that its listeners start are its children. `webplatform.service_worker.fetch_event.outcome` is `responded`, `fallback` (the event was not answered: the request is sent to the network) or `network_error`. The requests that the service worker does not handle (no `fetch` listener) are not traced.
- `webplatform.worker.start` traces the start of a dedicated, shared or service worker, from its creation (`new Worker()`, `new SharedWorker()`, or a service worker that is not running) to the end of the first run of its script. The fetch of its script and the run of its script are its children. `webplatform.worker.outcome` is `started`, `abrupt` (the script of a service worker threw an exception), `failed` (the script cannot be fetched or parsed) or `terminated` (the worker ended before its script ran); the status is `Error` for `abrupt` and `failed`. The activities of a worker are not children of the code that created it.
- `webplatform.print` traces the printing of a document into a PDF document (`PrintToPdf` of `Meziantou.Framework.WebPlatform.PdfRendering`): the layout of the pages, and the rasterizations of what PDF cannot draw, are its children. `webplatform.print.pages` is the number of pages.
- `webplatform.devtools.command` traces a command of the DevTools protocol, from its reception to its response. Its display name is the method (e.g. `Runtime.callFunctionOn`). The work of a command of a page on the thread of its browser context is its child (the scripts it evaluates, the layouts, the screenshots), so the spans show whether a slow test waits for the protocol or for the page. `webplatform.devtools.target_session` is `false` for the commands of the browser.
- `url.full` is set for the `http:`, `https:` and `file:` URLs only (a `data:` URL contains its body), without the fragment. As the OpenTelemetry semantic conventions require, the user name and the password of the URL are replaced by `REDACTED`, and, as in `System.Net.Http`, the query is replaced by `*`, since it often contains tokens or signatures (`https://REDACTED:REDACTED@example.com/page?*`). The fetch activity ends when its response is available, before its body is read.
- `webplatform.fetch.cache_state` is `local` for a response of the HTTP cache, and `validated` for a stored response validated by the server.

The status of an activity is `Error` when the operation fails. Its `error.type` tag is the type of the exception, or `network_error` or `aborted` for a fetch whose response is a network error.

## Metrics

| Name | Type | Unit | Tags |
| --- | --- | --- | --- |
| `meziantou.framework.web_platform.navigation.duration` | Histogram | `s` | `webplatform.navigation.top_level`, `webplatform.navigation.outcome` |
| `meziantou.framework.web_platform.parse.duration` | Histogram | `s` | `webplatform.document.type`, `error.type` |
| `meziantou.framework.web_platform.stylesheet.parse.duration` | Histogram | `s` | `error.type` |
| `meziantou.framework.web_platform.input_event.duration` | Histogram | `s` | `webplatform.event.type`, `error.type` |
| `meziantou.framework.web_platform.script.duration` | Histogram | `s` | `webplatform.script.type`, `error.type` |
| `meziantou.framework.web_platform.rendering_update.duration` | Histogram | `s` | |
| `meziantou.framework.web_platform.layout.duration` | Histogram | `s` | `webplatform.layout.in_rendering_update`, `webplatform.layout.box_tree` |
| `meziantou.framework.web_platform.layout.box_tree.duration` | Histogram | `s` | `webplatform.layout.box_tree` |
| `meziantou.framework.web_platform.paint.duration` | Histogram | `s` | `webplatform.paint.kind` |
| `meziantou.framework.web_platform.fetch.duration` | Histogram | `s` | `webplatform.fetch.destination`, `webplatform.fetch.cache_state`, `error.type` |
| `meziantou.framework.web_platform.raster.duration` | Histogram | `s` | `webplatform.raster.target`, `error.type` |
| `meziantou.framework.web_platform.image.decode.duration` | Histogram | `s` | `webplatform.image.format`, `error.type` |
| `meziantou.framework.web_platform.image.encode.duration` | Histogram | `s` | `webplatform.image.purpose`, `webplatform.image.format`, `error.type` |
| `meziantou.framework.web_platform.font.load.duration` | Histogram | `s` | `error.type` |
| `meziantou.framework.web_platform.font.decode.duration` | Histogram | `s` | `webplatform.font.format`, `error.type` |
| `meziantou.framework.web_platform.service_worker.fetch_event.duration` | Histogram | `s` | `webplatform.service_worker.fetch_event.outcome`, `error.type` |
| `meziantou.framework.web_platform.worker.start.duration` | Histogram | `s` | `webplatform.worker.kind`, `webplatform.worker.outcome` |
| `meziantou.framework.web_platform.print.duration` | Histogram | `s` | `error.type` |
| `meziantou.framework.web_platform.devtools.command.duration` | Histogram | `s` | `webplatform.devtools.method`, `error.type` |
| `meziantou.framework.web_platform.event_loop.task.duration` | Histogram | `s` | `webplatform.task.kind` |
| `meziantou.framework.web_platform.event_loop.queued_tasks` | ObservableGauge | `{task}` | |

All the browsing contexts share one meter.

- `meziantou.framework.web_platform.event_loop.task.duration` measures each task of an event loop and the microtask checkpoint that follows it. `webplatform.task.kind` is `task`, `scheduler` for the tasks of `scheduler.postTask` and `scheduler.yield`, or `idle` for the idle callbacks. A task that runs while another task spins the event loop is part of that task. Long tasks block the rendering updates and the input events of the page.
- `meziantou.framework.web_platform.event_loop.queued_tasks` is the number of tasks waiting in all the event loops that are not disposed. A timer counts once it is due and moved to the task queue. A number that keeps growing means the pages queue tasks faster than the host runs them. There is no activity per task.
- `webplatform.devtools.method` is `_OTHER` in the metrics for a method that does not exist: the clients choose the names, which must not create a series each.
- A script that runs while another script runs (e.g. inserted by `document.write`) has its own activity, but its duration is part of the duration of the outer script in `meziantou.framework.web_platform.script.duration`.

The [DevTools server](08-DevTools/01-Overview.md#performance-metrics) reports the time each page spends in its tasks, its scripts and its layouts with `Performance.getMetrics`.
