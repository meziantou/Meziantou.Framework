---
title: Loading pages
description: "Turn a document into a page with a browsing context: a window, a viewport, an event loop, and the resources the page needs."
---

A parsed document is only a tree. A [BrowsingContext](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContext) turns it into a page, as a tab of a browser: it has a [Window](cref:Meziantou.Framework.WebPlatform.Dom.Window), a
viewport, an event loop, a session history, and, when you allow it, the network, the cookies, the scripts and the
rendering. Navigate it to a URL to load a document:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/Dom/BrowsingContextTests.cs;region=WebPlatform_NavigateToResource;format=md-fenced-code-block;dedent=true -->
```csharp
using var context = new BrowsingContext();

// The callback returns the response, as a DocumentLoader would: here, an XML document
var document = context.Navigate("https://example.com/feed.xml", url => new DocumentResource("<feed><title>News</title></feed>")
{
    Headers = [new("Content-Type", "application/xml")],
});

Assert.Equal("application/xml", document.ContentType);
Assert.Equal("https://example.com/feed.xml", document.Url);
Assert.Equal("News", document.QuerySelector("title")!.TextContent);
```
<!-- endref -->

## Navigate

| Method | Loads |
| --- | --- |
| `Navigate(url, url => html)` | An HTML document from its text, synchronously |
| `Navigate(url, url => new DocumentResource(...))` | A document from a response: HTML, XML or text, from its text or its bytes, with its status and headers. A null resource is a network error |
| `NavigateAsync(url, ...)` | The same, and waits until the parser has finished (when a script engine makes it wait for a script) |
| `Navigate(url)` | The document returned by the [document loader](02-NetworkRequests.md), from a task of the event loop |

The URL of the document resolves its relative URLs and gives its origin, which the cookies, the storage and the security
checks use. The navigation adds an entry to the session history, and the loaded document becomes [BrowsingContext.Document](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContext.Document).
As in the browsers, the session history of a page keeps its 50 most recent entries (the navigations of its frames and
the `history.pushState()` calls included).
Before the first navigation, a browsing context has an `about:blank` document.

## Run the event loop

The `DOMContentLoaded` and `load` events, the documents of the `iframe` elements, the style sheets and the images are
loaded by the tasks of the event loop of the page. Run them:

<!-- ref:../../../samples/Meziantou.Framework.WebPlatform.Samples/ReadmeExamples.cs;region=WebPlatform_AllowNetworkRequests;format=md-fenced-code-block;dedent=true -->
```csharp
using var context = new BrowsingContext(new BrowsingContextOptions
{
    DocumentLoader = DocumentLoader.Create(),  // HTTP GET requests with a shared HttpClient (or pass your own)
    CookieJar = new CookieJar(),               // optional: the cookies (RFC 6265bis, document.cookie, cookieStore)
});

context.Navigate("https://example.com/");
await context.EventLoop.RunUntilIdleAsync(); // runs the tasks until the document and its resources are loaded

var document = context.Document;
```
<!-- endref -->

- `EventLoop.RunUntilIdleAsync()` runs the tasks until nothing is left, including the resources that are still loading.
- `EventLoop.RunUntilIdle()` runs the tasks that are already queued, without waiting.
- These methods do not wait for the timers that are not due yet (`setTimeout`, `setInterval`) nor for the animation
  frames: see [Time and the event loop](07-TimeAndTheEventLoop.md).

Use a browsing context from one thread at a time, the thread that runs its event loop.

## Options

[BrowsingContextOptions](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions) decides what the pages can do. Everything is off by default, except HSTS:

| Option | Allows |
| --- | --- |
| [DocumentLoader](cref:Meziantou.Framework.WebPlatform.Dom.DocumentLoader) | Network requests: documents, style sheets, images, frames, scripts, `fetch()` (see [Network requests](02-NetworkRequests.md)) |
| [HttpsUpgrades](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.HttpsUpgrades) | The upgrade of the `http:` navigations to `https:`, with a fallback to `http:` (see [Network requests](02-NetworkRequests.md#upgrade-the-navigations-to-https)) |
| [Hsts](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.Hsts) | The upgrade of the `http:` requests of the HSTS hosts to `https:`, on by default (see [Network requests](02-NetworkRequests.md#upgrade-the-requests-of-the-hsts-hosts)) |
| [CookieJar](cref:Meziantou.Framework.WebPlatform.Dom.CookieJar), [LocalStorage](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.LocalStorage) | Cookies and storage (see [Cookies and storage](03-CookiesAndStorage.md)) |
| [Viewport](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.Viewport), [UserAgent](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.UserAgent) | The size of the viewport and the emulated device (see [Viewport and devices](04-ViewportAndDevices.md)) |
| [ScriptEngine](cref:Meziantou.Framework.WebPlatform.Scripting.ScriptEngine), [WebAssemblyRuntime](cref:Meziantou.Framework.WebPlatform.WebAssembly.WebAssemblyRuntime) | Scripts and WebAssembly (see [Scripting](../06-Scripting/01-Overview.md)) |
| [RenderingBackend](cref:Meziantou.Framework.WebPlatform.Rendering.RenderingBackend) | Screenshots, printing, canvases and image decoding (see [Rendering](../07-Rendering/01-Overview.md)) |
| [TimeProvider](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.TimeProvider) | The clock of the event loop (see [Time and the event loop](07-TimeAndTheEventLoop.md)) |
| [Random](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.Random) | The generator of CSS `random()` and `Math.random()`, to get the same values on every run (see [Randomness](13-Randomness.md)) |
| [UseSystemFonts](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.UseSystemFonts) | The fonts installed on the machine (see [Fonts](../07-Rendering/06-Fonts.md)) |
| [Permissions](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.Permissions), [Geolocation](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.Geolocation), [ShowNotification](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.ShowNotification)... | The permissions, the clipboard, sharing, vibration, geolocation, notifications, the badge, the battery, the wake lock, the keyboard lock, the keyboard layout, the media session, the screen orientation, the virtual keyboard, the viewport segments, the compute pressure, the idle state and the device posture (see [Permissions and devices](08-PermissionsAndDevices.md)) |
| [MediaBackend](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.MediaBackend) | The media files of the `audio` and `video` elements (see [Audio and video](12-AudioAndVideo.md) and [Operating system codecs](14-OperatingSystemCodecs.md)) |
| [MediaCodecs](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.MediaCodecs) | The audio and video codecs of WebCodecs, `MediaRecorder` and `decodeAudioData()` (see [Audio and video codecs](10-AudioAndVideoCodecs.md) and [Operating system codecs](14-OperatingSystemCodecs.md)) |
| [UserAgentUI](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.UserAgentUI) | The prompts of the user agent: the credential chooser of the password and federated credentials, the account chooser of FedCM, the payment sheet of the Payment Request API, the wallet of the digital credentials (see [User agent UI](09-UserAgentUI.md)) |

The callbacks of the options report what happens in the pages: [ConsoleMessage](cref:Meziantou.Framework.WebPlatform.Scripting.ConsoleMessage) and [UnhandledScriptError](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.UnhandledScriptError) for the
scripts, [BrowsingContextCreated](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.BrowsingContextCreated) and [BrowsingContextDestroyed](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.BrowsingContextDestroyed) for the frames and the popups, [DocumentActivated](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.DocumentActivated) for
the navigations, and [UserPromptHandler](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.UserPromptHandler) answers `alert()`, `confirm()` and `prompt()`.

The first argument of every callback is a [CallbackContext](cref:Meziantou.Framework.WebPlatform.Dom.CallbackContext): where the callback was raised.
It has the [BrowsingContext](cref:Meziantou.Framework.WebPlatform.Dom.CallbackContext.BrowsingContext), the [Global](cref:Meziantou.Framework.WebPlatform.Dom.CallbackContext.Global)
object (a window, a worker or a worklet), and the [Window](cref:Meziantou.Framework.WebPlatform.Dom.CallbackContext.Window) and
[Document](cref:Meziantou.Framework.WebPlatform.Dom.CallbackContext.Document) when the global object is a window. Use it to know
which page or frame a message comes from:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/Dom/BrowsingContextTests.cs;region=WebPlatform_CallbackContext;format=md-fenced-code-block;dedent=true -->
```csharp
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
```
<!-- endref -->

The callbacks raised by a browsing context (its creation, its navigations, the downloads, fullscreen and pointer lock)
always have a `BrowsingContext`. The callbacks raised by scripts (the console messages, the unhandled errors and the
content security policy violations) can come from a worker or a worklet: their `BrowsingContext` is null, and `Global` is
the worker or worklet global scope.

## Frames and popups

The `iframe` elements get nested browsing contexts ([BrowsingContext.Children](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContext.Children), [HtmlIFrameElement.ContentDocument](cref:Meziantou.Framework.WebPlatform.Dom.HtmlIFrameElement.ContentDocument)),
which share the event loop and the options of their page. As in the browsers, the number of frames is limited: a frame
nested in 20 frames, or added to a page that already has 1000 frames, gets no browsing context (its `contentWindow` is
`null`). `window.open()` creates a popup: another top-level browsing
context of the same group. Its `width`, `height`, `left` and `top` features give the size of its viewport and its position
on the screen, and its scripts can change them with `resizeTo()`, `resizeBy()`, `moveTo()` and `moveBy()` (a popup is
not smaller than 100 CSS pixels, and its position is not negative). These methods do nothing in the other windows.

The speculation rules of a page can prerender another page in a hidden top-level browsing context, which a navigation to
its URL activates. Until it is activated, a prerendering page does not move nor resize its window, its workers fetch their
script but do not start, its media elements do not load their resource, and its `registerProtocolHandler()` and
`unregisterProtocolHandler()` calls are applied when it is activated. `WindowClient.navigate()` rejects with a `TypeError`
when a service worker navigates a prerendering page (its frames can be navigated).

## Dispose the page

[BrowsingContext.Dispose()](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContext.Dispose) discards the page: its documents and the documents of its frames are destroyed, the pending
requests are canceled, and the pending tasks and timers are dropped. No event is fired: to run the `pagehide` and
`unload` handlers first, call [TryClose()](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContext.TryClose), which closes the page as a user closes a tab.

## In this section

- [Network requests](02-NetworkRequests.md): load pages and resources from the network, from memory or from the disk,
  and filter the requests.
- [Cookies and storage](03-CookiesAndStorage.md): share and persist the cookies, the local storage and the other stores.
- [Viewport and devices](04-ViewportAndDevices.md): the size of the viewport, the device pixel ratio, mobile devices, the
  color scheme.
- [Layout and geometry](05-LayoutAndGeometry.md): the positions and sizes of the elements, hit testing and scrolling.
- [User input](06-UserInput.md): click, tap, scroll and type as a user.
- [Time and the event loop](07-TimeAndTheEventLoop.md): timers, animations and fake clocks.
- [Permissions and devices](08-PermissionsAndDevices.md): answer the permission prompts, and simulate the clipboard,
  sharing, vibration, geolocation, notifications, the badge, the battery, the wake lock, the keyboard lock, the keyboard
  layout, the media session, the screen orientation, the virtual keyboard, the viewport segments, the compute pressure,
  the idle state and the device posture.
- [User agent UI](09-UserAgentUI.md): answer the prompts of the user agent: the credential and account choosers, the payment sheet and the wallet.
- [Audio and video codecs](10-AudioAndVideoCodecs.md): plug the codecs of WebCodecs and `MediaRecorder`, create video
  frames and audio data, parse codec strings, and record streams.
- [Peer connections](11-PeerConnections.md): connect the WebRTC connections of the pages to each other, and exchange
  data channel messages and tracks.
- [Audio and video](12-AudioAndVideo.md): load the files of the media elements, read their duration, dimensions and
  tracks, and play them with or without decoding them.
- [Operating system codecs](14-OperatingSystemCodecs.md): decode the audio and the video with the codecs of macOS,
  Windows and Linux.
