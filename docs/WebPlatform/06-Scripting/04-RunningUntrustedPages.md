---
title: Running untrusted pages
description: Bound the time and the memory of the scripts, keep the event loop under control, and filter the requests of untrusted pages.
---

The scripts run in your process. A page you do not control can loop forever, allocate memory, keep the event loop busy, or make your server send requests. The engine and the browsing context give you the means to bound each of these.

## Bound the scripts

[JavaScriptScriptEngineOptions](cref:Meziantou.Framework.WebPlatform.JavaScript.JavaScriptScriptEngineOptions) limits each entry into JavaScript (a script, an event listener, a timer callback, a microtask):

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/JavaScriptScriptEngineTests.cs;region=WebPlatformJavaScript_Limits;format=md-fenced-code-block;dedent=true -->
```csharp
var errors = new List<ScriptError>();
using var engine = new JavaScriptScriptEngine(new JavaScriptScriptEngineOptions
{
    Timeout = TimeSpan.FromSeconds(2),   // per script, event listener or timer callback
    MaxStatements = 100_000,             // loop iterations and calls
    MemoryLimit = 64 * 1024 * 1024,      // bytes allocated
});

using var context = new BrowsingContext(new BrowsingContextOptions
{
    ScriptEngine = engine,
    UnhandledScriptError = (_, error) => errors.Add(error),
});

var document = await context.NavigateAsync("https://example.com/", _ => """
    <script>while (true) { }</script>
    <p>The page goes on after the script is stopped</p>
    """);
await context.EventLoop.RunUntilIdleAsync();

Assert.Single(errors);
Assert.NotNull(document.QuerySelector("p"));
```
<!-- endref -->

- [Timeout](cref:Meziantou.Framework.WebPlatform.JavaScript.JavaScriptScriptEngineOptions.Timeout) (10 seconds by default), [MemoryLimit](cref:Meziantou.Framework.WebPlatform.JavaScript.JavaScriptScriptEngineOptions.MemoryLimit) (256 MB allocated by default), [RecursionLimit](cref:Meziantou.Framework.WebPlatform.JavaScript.JavaScriptScriptEngineOptions.RecursionLimit) (512 calls by default), [RegexTimeout](cref:Meziantou.Framework.WebPlatform.JavaScript.JavaScriptScriptEngineOptions.RegexTimeout) (2 seconds by default) and [MaxStatements](cref:Meziantou.Framework.WebPlatform.JavaScript.JavaScriptScriptEngineOptions.MaxStatements) (no limit by default) stop the script that exceeds them, and report the error to [UnhandledScriptError](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.UnhandledScriptError). The page goes on.
- [ScriptError.TerminationException](cref:Meziantou.Framework.WebPlatform.Scripting.ScriptError.TerminationException) tells a script that exceeded a limit from a script that threw an error. With this engine, it is a [JsTerminationException](cref:Meziantou.Framework.JavaScriptEngine.JsTerminationException), whose [Reason](cref:Meziantou.Framework.JavaScriptEngine.JsTerminationException.Reason) is the limit. It is null for the other errors, whatever their message.
- The engine has no access to .NET: the scripts only see the DOM, the web APIs and the JavaScript built-ins, and the functions you add in [OnRealmCreated](cref:Meziantou.Framework.WebPlatform.JavaScript.JavaScriptScriptEngine.OnRealmCreated).

## Bound the page

The limits apply to each entry into JavaScript, not to the page: a page can start a timer every millisecond (`setInterval(f, 0)`) and keep the event loop busy forever. Bound the time you run it: pass a `CancellationToken` to [RunUntilIdleAsync()](cref:Meziantou.Framework.WebPlatform.Dom.DomEventLoop.RunUntilIdleAsync) and [WaitForNextTimerAsync()](cref:Meziantou.Framework.WebPlatform.Dom.DomEventLoop.WaitForNextTimerAsync), and stop waiting for the timers after a while. The token stops the event loop between two tasks, between two microtasks, between two tokens of a document that is parsed, while it waits, and while a script runs WebGPU commands ([what stops the commands](../07-Rendering/09-WebGPU.md#configuring-the-backend)); a running script is only stopped by the limits of its engine. Then dispose the browsing context.

The screenshots and the printing run without a script, so the limits of the scripts do not apply to them: pass a `CancellationToken` to [TakeScreenshot()](cref:Meziantou.Framework.WebPlatform.Imaging.ImagingScreenshotExtensions.TakeScreenshot) or [PrintToPdf()](cref:Meziantou.Framework.WebPlatform.PdfRendering.PdfPrintExtensions.PrintToPdf) to bound their time. The token stops the computation of the styles, the layout, and the search of the breaks between the pages.

The microtasks run until their queue is empty, as in the browsers: microtasks that queue other microtasks (`(async () => { for (;;) await 0; })()`) run forever. The limits apply to each microtask, not to all of them, so that a page can do long work in small asynchronous steps: only the token stops these microtasks. They also run during the navigation, after each script: pass the token to [NavigateAsync()](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContext.NavigateAsync) too. It stops the microtasks, and the parser between two tokens of the markup. Nothing is lost: the next call that runs the event loop runs the remaining microtasks, then the parser goes on. When the token is already canceled, `NavigateAsync()` does not navigate. Dispose the browsing context to stop the page for good. [Navigate()](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContext.Navigate) and [RunUntilIdle()](cref:Meziantou.Framework.WebPlatform.Dom.DomEventLoop.RunUntilIdle) have no token: do not call them with a page you do not trust.

The web APIs have limits of their own, as in the browsers:

- The operations of Web Crypto whose cost the page chooses (the iterations of PBKDF2, the passes of Argon2, the length of an RSA key) run in a task of the event loop: [Timeout](cref:Meziantou.Framework.WebPlatform.JavaScript.JavaScriptScriptEngineOptions.Timeout) stops them, and they fail with an `OperationError` when the token of the event loop is canceled. The memory of Argon2, the generated keys and the outputs that [MemoryLimit](cref:Meziantou.Framework.WebPlatform.JavaScript.JavaScriptScriptEngineOptions.MemoryLimit) does not allow are an `OperationError` too, which is how the specification reports the failure of an operation: the page can handle it, and the script is not stopped. With the default limit, Argon2 can use a little less than 256 MB; set a higher [MemoryLimit](cref:Meziantou.Framework.WebPlatform.JavaScript.JavaScriptScriptEngineOptions.MemoryLimit) for the pages that need more. The generation of an RSA key by the operating system cannot be interrupted: the script stops, but the generation goes on in the background until its end, and at most 4 of them run at the same time for a page (with its frames, its popups and its workers). The generations of a page do not delay the ones of the browsing contexts that you create for other pages.
- The memories of the WebAssembly modules count toward [MemoryLimit](cref:Meziantou.Framework.WebPlatform.JavaScript.JavaScriptScriptEngineOptions.MemoryLimit). A page can also keep the memories that several scripts create: set [WasmWebAssemblyRuntime.MaxTotalMemorySize](cref:Meziantou.Framework.WebPlatform.Wasm.WasmWebAssemblyRuntime.MaxTotalMemorySize) to limit their total size (see [WebAssembly](05-WebAssembly.md)).
- The output of a `DecompressionStream` counts toward [MemoryLimit](cref:Meziantou.Framework.WebPlatform.JavaScript.JavaScriptScriptEngineOptions.MemoryLimit) while it is produced: a small chunk that decompresses to gigabytes stops the script when it reaches the limit.
- When a script reads the geometry or the styles of the page, the library computes the styles and the layout first. [Timeout](cref:Meziantou.Framework.WebPlatform.JavaScript.JavaScriptScriptEngineOptions.Timeout) stops this computation too, whatever the content of the page (many boxes without text, grid tracks, floats, `@scope` rules). The next read computes what remains.
- The memory that a script uses to lay out texts (when it reads the geometry of the page, or calls `measureText()` or `getComputedTextLength()`) counts toward [MemoryLimit](cref:Meziantou.Framework.WebPlatform.JavaScript.JavaScriptScriptEngineOptions.MemoryLimit) during the layout.
- The drawings of a 2D canvas are done when the page reads its pixels or displays it. When a script needs them, [Timeout](cref:Meziantou.Framework.WebPlatform.JavaScript.JavaScriptScriptEngineOptions.Timeout) stops them, including in the middle of a costly blur, filter, dashed stroke or pattern: the drawings that were not done are lost. In the browser (WebAssembly), the drawings only stop between two of them.
- A page (with its frames) keeps at most 10,000 methods and header names of the responses to the CORS-preflight requests, and 1,000 for each URL. The oldest ones are dropped: the next request to their URL sends another CORS-preflight request.
- A browsing context group runs at most 512 dedicated and shared workers at the same time (the limit of Firefox for a site), each on its own thread. A worker created beyond it fails: an `error` event is fired at the `Worker` or `SharedWorker` object.
- `decodeAudioData()` rejects with an `EncodingError` a file whose decoded samples take more than [BrowsingContextOptions.MaxDecodedAudioSize](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.MaxDecodedAudioSize) bytes: a compressed file of a few kilobytes can describe hours of audio. The default is about 2 GB, the size of the largest `AudioBuffer` channel: set a lower value for untrusted pages. With the [codecs of the operating system](../05-LoadingPages/14-OperatingSystemCodecs.md), the option also limits the audio that the FLAC and PCM decoders of the library decode from one chunk of an `AudioDecoder` (WebCodecs), which is then closed with an `EncodingError`, and from one packet of a media element. The decoding runs in several tasks, outside of the time and memory limits of the scripts.
- A page chooses the size of the render quantum of an audio context (`renderSizeHint`). The rendering runs outside of the scripts, but the memory limit of a script applies to the buffers of the graph: the script that connects a node, starts a source, or sets a number of channels is terminated when the rendering of the graph would need more memory than the script can still allocate.

## Filter the requests

The scripts, the frames and the navigations request URLs through the [DocumentLoader](cref:Meziantou.Framework.WebPlatform.Dom.DocumentLoader). [DocumentLoader.Create()](cref:Meziantou.Framework.WebPlatform.Dom.DocumentLoader.Create) requests any URL, including the services of your private network: give untrusted pages a loader that filters the destinations (see [Network requests](../05-LoadingPages/02-NetworkRequests.md#protect-your-network-from-untrusted-pages)), or no loader at all.

## The other protections of the browsers

The library implements the security model of the browsers between the pages: the same-origin policy, CORS, the content security policies (`Content-Security-Policy`), the sandboxed frames, mixed content and Trusted Types. They protect the pages from each other; they do not protect your process from a page.

Some web APIs (`fetch()`, `Request` and `Response`, the streams, the Cache API, Web Crypto and observables) are written in JavaScript and run in the realm of the page. They use the built-ins that the realm had when it was created, not the ones of its global object: a page that replaces or patches them (e.g. `WeakMap.prototype.set` or `Array.prototype`) does not see the internal state of these objects, such as the body of an opaque response. The same applies to the other parts of the platform that run JavaScript code in the page: `structuredClone()` and `postMessage()` (which do not expose the key material of a non-extractable `CryptoKey`), `WebAssembly.compileStreaming()`, the promises returned by the web APIs, the errors that they throw, the observable arrays (e.g. `document.adoptedStyleSheets`), and the iterators of the interfaces and of the file system directories. These APIs also call the original methods of the interfaces (e.g. `Headers.prototype.append` or the getters of `AbortSignal`), not the ones that the page replaced.
