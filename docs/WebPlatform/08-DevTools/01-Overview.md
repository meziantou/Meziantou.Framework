---
title: DevTools protocol
description: Automate the pages of the engine with Playwright (connectOverCDP), Puppeteer and the other Chrome DevTools Protocol clients, as a headless Chromium.
---

The `Meziantou.Framework.WebPlatform.DevTools` package is a [Chrome DevTools Protocol](https://chromedevtools.github.io/devtools-protocol/) (CDP) server whose browser is this engine. The CDP clients see a headless Chromium: Playwright connects to it with `ConnectOverCDPAsync`, Puppeteer with its WebSocket endpoint. No browser is installed or started: the pages run in the process of the server.

<InstallNuGetPackage Id="Meziantou.Framework.WebPlatform.DevTools" />

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.DevTools.Tests/DevToolsServerTests.cs;region=DevToolsServer_ConnectOverCDP;format=md-fenced-code-block;dedent=true -->
```csharp
await using var server = new DevToolsServer(); // no DocumentLoader: the pages use page.SetContentAsync() and the routes
await server.StartAsync();

using var playwright = await Microsoft.Playwright.Playwright.CreateAsync();
await using var browser = await playwright.Chromium.ConnectOverCDPAsync(server.HttpEndpoint.ToString());
var context = await browser.NewContextAsync();
var page = await context.NewPageAsync();
await page.SetContentAsync("""
    <label for=name>Name</label><input id=name>
    <button onclick="document.querySelector('output').textContent = 'Hello ' + document.querySelector('input').value">Greet</button>
    <output></output>
    """);

await page.GetByLabel("Name").FillAsync("World");
await page.GetByRole(AriaRole.Button, new() { Name = "Greet" }).ClickAsync();
await Assertions.Expect(page.Locator("output")).ToHaveTextAsync("Hello World");
var screenshot = await page.ScreenshotAsync();
```
<!-- endref -->

## Versions

The clients drive the server with the commands of the protocol of Chromium, so any version of Playwright can connect: the server reports itself as Chromium [DevToolsServer.ChromiumVersion](cref:Meziantou.Framework.WebPlatform.DevTools.DevToolsServer.ChromiumVersion). The features that Playwright implements in its own process work as with Chromium: the auto-waiting, the selectors and the assertions, the tracing, the HAR recording, the clock (`page.Clock`), the locator handlers and the aria snapshots.

## How it works

Each connection gets its own browser: its default browser context and the browser contexts it creates. They are closed when the client disconnects. Each browser context runs its pages on its own thread, with its own script engine, cookies and storage; each page is a [BrowsingContext](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContext), and each frame a nested browsing context.

A page created by a client runs once the client lets it run (`Runtime.runIfWaitingForDebugger`, as Chromium does with the targets that wait for the debugger). The user agent, the locale and the time zone that the client sets before (the `Emulation` domain, the `UserAgent`, `Locale` and `TimezoneId` options of `NewContextAsync`) are the ones of the browser context: they apply to its pages from its first page that runs, and they cannot change afterwards.

The pages are rendered by this engine: the scripts run with the [JavaScript engine](../06-Scripting/01-Overview.md), the screenshots with the [Imaging backend](../07-Rendering/02-Screenshots.md) and the PDF with the [PDF printing](../07-Rendering/04-PdfOutput.md).

## Performance metrics

`Performance.getMetrics` (Puppeteer's `page.metrics()`) returns the metrics of a page once a client enables the `Performance` domain, like Chromium, which returns none before:

| Name | Value |
| --- | --- |
| `Timestamp` | The time of the metrics, in seconds |
| `Frames`, `Documents` | The number of frames of the page, and of their documents |
| `Nodes` | The number of nodes of the documents, the nodes of the shadow trees included |
| `LayoutCount`, `LayoutDuration` | The number of layouts, and the time they took in seconds |
| `ScriptDuration` | The time spent running the scripts of the page, in seconds |
| `TaskDuration` | The time spent in the tasks of the event loop, in seconds |

The counts and the durations start at `Performance.enable`. The durations are the ones of the event loop of the page, which the pages of a browser context opened by each other (`window.open`) share. The style computation is part of the layout: there is no `RecalcStyleCount`. The JavaScript heap sizes are not reported. To collect these measures without a client, use the [telemetry](../11-Telemetry.md).

## End of the navigations

As in Chromium, `Page.navigate` returns the error `net::ERR_ABORTED` when the navigation ends without a document: another navigation replaces it, the page or the client stops it, its response is a download or has no content (204 or 205), or it is redirected to a URL of another application (`mailto:`). A navigation to a fragment of the document has no `loaderId`: it replaces the ongoing navigation, and the navigations that the page starts next (e.g. in a `hashchange` event handler) continue. `Page.frameRequestedNavigation` is only sent for the navigations that the page starts.

## Responses kept for the clients

While a client has the `Network` domain enabled (Playwright and Puppeteer enable it), the server keeps the bodies of the responses of each page for `Network.getResponseBody` (`response.TextAsync()`). As in Chromium, it keeps 200 MB per page: the oldest bodies are removed first, and a larger body is not kept. Nothing is kept for the pages without the `Network` domain.

A client that does not read its messages is disconnected when more than 256 MB of messages wait for it.

## Not supported

- The isolated worlds (`Page.createIsolatedWorld`, the utility world of Playwright) run in the realm of the main world: the scripts of the page can see the changes of their built-ins.
- The pages are the only targets: the frames are not separate targets, and the workers and the service workers are not reported.
- The nodes of the `DOM` domain are identified by their `backendNodeId` and by the objects of the `Runtime` domain: the `nodeId` of the DOM agent of Chromium is not supported.
- The screencast (the video recording of Playwright), the coverage (empty), the performance traces of Chromium, the downloads, the interception of the responses (the `Response` stage of the `Fetch` domain), the frames of the WebSockets, the WebP screenshots, and the DevTools front end.
- The geolocation, the permissions, the certificate errors, the cache settings and the bypass of the content security policy are ignored: the network options belong to the [DocumentLoader](cref:Meziantou.Framework.WebPlatform.Dom.DocumentLoader).
- The requests of `APIRequestContext` (`context.APIRequest`) are sent by the Playwright driver, not by the server.
- Playwright enumerates `localStorage` with `Object.keys()` to save the storage state: as in Chromium, a key named as a method of `Storage` (e.g. `key`) is not saved.
- The pages of a browser context share a thread: a dialog (`alert()`), a synchronous `XMLHttpRequest` that waits for the client or a long script stops the other pages of the context until it ends. Use a browser context per page to isolate them.
- `Page.navigate` returns once the response is complete, and `fetch()` resolves once its body is complete: the server reads the whole body of a response before the page and the clients get it.
- `Runtime.evaluate` with `replMode` accepts an expression with a top-level `await` (`await page.load()`). The statements with `await` (`const x = await f()`), and the declaration again of a `let` or `const`, are syntax errors.
- `Emulation.setScriptExecutionDisabled` stops the scripts of the page, also the ones of the current document (its listeners, its timers), and not the ones that the clients evaluate. In a document whose scripts ran before, the functions that the clients gave to the page (a listener, a timer) stop too; in Chromium, the ones of an isolated world continue, except the timers.
- `Storage.clearDataForOrigin` and the other commands of the `Storage` domain, except the cookies.
- The messages of the server replace the lone surrogates of their strings (a JavaScript string can have them, e.g. a value returned with `returnByValue`) with U+FFFD, where Chromium keeps them. The lone surrogates of the messages of the clients are kept, as `JSON.parse` does.

The commands that the server does not know return the error `-32601`, as in Chromium.

### Commands without effect

The automation libraries send these commands when they set up a page. The server accepts them, but they do nothing (the coverage and the accessibility tree they return are empty):

| Domain | Commands |
| --- | --- |
| `Accessibility` | `disable`, `enable`, `getFullAXTree` |
| `Animation` | `disable`, `enable`, `releaseAnimations`, `setPaused`, `setPlaybackRate` |
| `Audits` | `disable`, `enable` |
| `Autofill` | `disable`, `enable`, `setAddresses` |
| `BackgroundService` | `startObserving`, `stopObserving` |
| `Browser` | `cancelDownload`, `grantPermissions`, `resetPermissions`, `setDockTile`, `setDownloadBehavior`, `setPermission`, `setWindowBounds` |
| `Cast` | `disable`, `enable` |
| `CSS` | `disable`, `enable`, `forcePseudoState`, `getStyleSheetText`, `setLocalFontsEnabled`, `startRuleUsageTracking`, `stopRuleUsageTracking`, `trackComputedStyleUpdates` |
| `Database` | `disable`, `enable` |
| `Debugger` | `disable`, `enable`, `getScriptSource`, `removeBreakpoint`, `resume`, `setAsyncCallStackDepth`, `setBlackboxExecutionContexts`, `setBlackboxPatterns`, `setBlackboxedRanges`, `setBreakpointsActive`, `setPauseOnExceptions`, `setSkipAllPauses` |
| `DeviceAccess` | `disable`, `enable` |
| `DOM` | `disable`, `enable`, `markUndoableState`, `setInspectedNode` |
| `DOMDebugger` | `removeDOMBreakpoint`, `removeEventListenerBreakpoint`, `removeInstrumentationBreakpoint`, `removeXHRBreakpoint` |
| `DOMSnapshot` | `disable`, `enable` |
| `DOMStorage` | `disable`, `enable` |
| `Emulation` | `clearGeolocationOverride`, `clearIdleOverride`, `setAutoDarkModeOverride`, `setAutomationOverride`, `setCPUThrottlingRate`, `setDataSaverOverride`, `setDocumentCookieDisabled`, `setEmulatedVisionDeficiency`, `setFocusEmulationEnabled`, `setGeolocationOverride`, `setHardwareConcurrencyOverride`, `setIdleOverride`, `setPageScaleFactor`, `setPressureSourceOverrideEnabled`, `setScrollbarsHidden`, `setSensorOverrideEnabled`, `setSmallViewportHeightDifferenceOverride`, `setVisibleSize` |
| `EventBreakpoints` | `disable` |
| `FedCm` | `disable`, `enable`, `resetCooldown` |
| `HeadlessExperimental` | `disable`, `enable` |
| `HeapProfiler` | `collectGarbage`, `disable`, `enable` |
| `IndexedDB` | `disable`, `enable` |
| `Input` | `setIgnoreInputEvents` |
| `Inspector` | `disable`, `enable` |
| `LayerTree` | `disable`, `enable` |
| `Log` | `clear`, `disable`, `enable`, `startViolationsReport`, `stopViolationsReport` |
| `Media` | `disable`, `enable` |
| `Memory` | `forciblyPurgeJavaScriptMemory`, `prepareForLeakDetection`, `setPressureNotificationsSuppressed`, `simulatePressureNotification` |
| `Network` | `clearAcceptedEncodingsOverride`, `clearBrowserCache`, `enableReportingApi`, `setAcceptedEncodings`, `setAttachDebugStack`, `setBypassServiceWorker`, `setCacheDisabled`, `setCookieControls` |
| `Overlay` | `disable`, `enable`, `hideHighlight`, `highlightFrame`, `highlightNode`, `highlightQuad`, `highlightRect`, `highlightSourceOrder`, `setInspectMode`, `setPausedInDebuggerMessage`, `setShowAdHighlights`, `setShowContainerQueryOverlays`, `setShowDebugBorders`, `setShowFPSCounter`, `setShowFlexOverlays`, `setShowGridOverlays`, `setShowHinge`, `setShowHitTestBorders`, `setShowIsolatedElements`, `setShowLayoutShiftRegions`, `setShowPaintRects`, `setShowScrollBottleneckRects`, `setShowScrollSnapOverlays`, `setShowViewportSizeOnResize`, `setShowWebVitals`, `setShowWindowControlsOverlay` |
| `Page` | `bringToFront`, `clearCompilationCache`, `crash`, `resetNavigationHistory`, `screencastFrameAck`, `setAdBlockingEnabled`, `setBypassCSP`, `setDownloadBehavior`, `setFontFamilies`, `setFontSizes`, `setPrerenderingAllowed`, `setRPHRegistrationMode`, `setSPCTransactionMode`, `setWebLifecycleState`, `startScreencast`, `stopScreencast` |
| `Preload` | `disable`, `enable` |
| `Profiler` | `disable`, `enable`, `setSamplingInterval`, `startPreciseCoverage`, `stopPreciseCoverage`, `takePreciseCoverage` |
| `Runtime` | `discardConsoleEntries`, `setAsyncCallStackDepth`, `setCustomObjectFormatterEnabled`, `setMaxCallStackSizeToCapture`, `terminateExecution` |
| `Security` | `disable`, `enable`, `setIgnoreCertificateErrors`, `setOverrideCertificateErrors` |
| `ServiceWorker` | `disable`, `enable`, `setForceUpdateOnPageLoad` |
| `Target` | `activateTarget`, `setRemoteLocations` |
| `WebAuthn` | `disable`, `enable` |

See also the [limitations of the engine](../09-Limitations.md).

## In this section

- [Hosting the server](02-HostingTheServer.md): start the server in your process or in ASP.NET Core, and let the pages use the network.
- [Command-line tool](03-CommandLineTool.md): run the server from the command line, for the clients of any language.
