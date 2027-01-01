using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Runtime.Versioning;
using System.Text;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>Options of a <see cref="BrowsingContext"/>, shared by its nested browsing contexts.</summary>
/// <remarks>
/// Copy the options with a <c>with</c> expression to change some of them (<c>options with { UserAgent = "..." }</c>). A copy
/// made after a browsing context used the options shares their default clipboard and permission store (see
/// <see cref="Clipboard"/> and <see cref="Permissions"/>). The state that the browsing contexts learn from the sites (the
/// HSTS hosts, the shown notifications, the FedCM accounts and login status, and the origins that require user mediation)
/// is not shared with a copy.
/// </remarks>
public sealed partial record BrowsingContextOptions
{
    private readonly bool? _scriptingEnabled;
    private readonly bool? _declarativeRefreshEnabled;
    private SystemClipboard? _defaultClipboard;
    private PermissionStore? _defaultPermissions;
    private LearnedState? _learnedState;

    /// <summary>
    /// Gets or sets the loader of the documents of the navigations (e.g. the <c>src</c> of an <c>iframe</c>, or
    /// <c>location.href = url</c>). Nothing is fetched by the library: when this is null, the navigations to URLs other
    /// than <c>about:blank</c> and <c>about:srcdoc</c> result in error documents.
    /// </summary>
    public DocumentLoader? DocumentLoader { get; init; }

    /// <summary>
    /// Gets or sets the cookie store of the browsing contexts: the cookies of <see cref="Document.Cookie"/> and of the Cookie
    /// Store API (<c>window.cookieStore</c>), given to <see cref="DocumentLoader"/> with each request (see
    /// <see cref="DocumentRequest.GetCookieHeader"/> and <see cref="DocumentRequest.StoreCookies"/>). The default is null:
    /// the documents have no cookies. The jar can be shared by several browsing contexts; create it with the
    /// <see cref="TimeProvider"/> of the browsing contexts to measure the expiry times with their clock. The browsing contexts
    /// that have the same <see cref="DocumentLoader"/> share their HTTP cache only when they have the same jar.
    /// </summary>
    public CookieJar? CookieJar { get; init; }

    /// <summary>
    /// Gets or sets the history of the visited links of the browsing contexts, which the <c>:visited</c> pseudo-class matches
    /// against (https://drafts.csswg.org/selectors-4/#link). The default is null: no link is visited (every link matches
    /// <c>:link</c>), nothing is recorded, and the rendering of a document does not depend on the documents loaded before it.
    /// With a store (e.g. an <see cref="InMemoryVisitedLinkStore"/>, which can be shared by several browsing contexts), the
    /// navigations of the browsing contexts are recorded in it (see <see cref="VisitedLinkStore.Add"/>), and the visited links
    /// are painted with the colors of the <c>:visited</c> rules; the scripts cannot observe which links are visited
    /// (<c>getComputedStyle()</c>, <c>matches()</c> and the other APIs answer as if every link was unvisited).
    /// </summary>
    public VisitedLinkStore? VisitedLinks { get; init; }

    /// <summary>
    /// Gets or sets the maximum number of documents that a top-level browsing context keeps in its back/forward cache
    /// (https://html.spec.whatwg.org/multipage/browsing-the-web.html#note-bfcache). A document that the browsing context
    /// navigates away from is kept alive in its session history entry when it is eligible: the <c>pagehide</c> event is fired
    /// with <c>persisted</c> set to true instead of the <c>unload</c> event, its tasks and timers are suspended, and a
    /// traversal to the entry (e.g. <c>history.back()</c>) makes it the active document again, firing <c>pageshow</c> with
    /// <c>persisted</c> set to true, instead of loading it again. As in the browsers, a document is not eligible when it has
    /// <c>unload</c> event listeners, an open <c>WebSocket</c>, held web locks, or when its response is not a successful
    /// HTTP(S) response to a <c>GET</c> request whose <c>Cache-Control</c> header does not contain <c>no-store</c>, or when
    /// its browsing context group has other top-level browsing contexts (e.g. a popup opened without <c>noopener</c>). When
    /// the cache is full, the document cached first is evicted. The default is 6 (as in Chromium); 0 disables the cache.
    /// </summary>
    public int BackForwardCacheSize { get; init; } = 6;

    /// <summary>
    /// Gets or sets the local storage areas of the browsing contexts (<c>window.localStorage</c>), keyed by origin. The
    /// default is null: each browsing context created by the application has its own storage shed, shared by its auxiliary
    /// browsing contexts. A shed can be shared by several browsing contexts: the <c>storage</c> events are fired at the
    /// windows of all of them. A shed created with a <see cref="WebStoragePersistence"/> persists the items.
    /// </summary>
    public StorageShed? LocalStorage { get; init; }

    /// <summary>
    /// Gets or sets the storage of the IndexedDB databases of the browsing contexts and of their workers
    /// (<c>indexedDB</c>), e.g. a database or a <see cref="InMemoryIndexedDBBackend"/> shared by several browsing contexts.
    /// The default is null: each browsing context created by the application has its own in-memory databases, shared by
    /// its auxiliary browsing contexts and their workers.
    /// </summary>
    public IndexedDBBackend? IndexedDB { get; init; }

    /// <summary>
    /// Gets or sets the storage of the caches of the Cache API of the browsing contexts and of their workers
    /// (<c>caches</c>), e.g. a database or a <see cref="InMemoryCacheStorageBackend"/> shared by several browsing contexts.
    /// The default is null: each browsing context created by the application has its own in-memory caches, shared by its
    /// auxiliary browsing contexts and their workers.
    /// </summary>
    public CacheStorageBackend? CacheStorage { get; init; }

    /// <summary>
    /// Gets or sets the storage of the origin private file systems of the browsing contexts and of their workers
    /// (<c>navigator.storage.getDirectory()</c>), e.g. a directory, a database or a <see cref="InMemoryFileSystemBackend"/>
    /// shared by several browsing contexts. The default is null: each browsing context created by the application has its
    /// own in-memory file systems, shared by its auxiliary browsing contexts and their workers.
    /// </summary>
    public FileSystemBackend? FileSystem { get; init; }

    /// <summary>
    /// Gets or sets the storage of the persistent key sessions of Encrypted Media Extensions (the <c>persistent-license</c>
    /// sessions of Clear Key, and their records of license destruction), e.g. a database or a
    /// <see cref="InMemoryMediaKeysStorageBackend"/> shared by several browsing contexts. The default is null: each browsing
    /// context created by the application has its own in-memory storage, shared by its auxiliary browsing contexts.
    /// </summary>
    public MediaKeysStorageBackend? MediaKeysStorage { get; init; }

    /// <summary>
    /// Gets or sets the options of the storage of the origins (<c>navigator.storage</c>): the quota that
    /// <c>estimate()</c> reports and that the origin private file system enforces, and the answer to <c>persist()</c>. The
    /// default is null: the quota is <see cref="StorageOptions.DefaultQuota"/>, and the storage is never persistent.
    /// </summary>
    public StorageOptions? Storage { get; init; }

    /// <summary>
    /// Gets or sets the Network Error Logging policies of the origins (https://w3c.github.io/network-error-logging/): the
    /// <c>NEL</c> header of a secure response sets the policy of its origin, and the requests to an origin that has a policy
    /// generate <c>network-error</c> reports, sent to the endpoint of the policy. The cache can be shared by several browsing
    /// contexts. The default is null: Network Error Logging is disabled, the <c>NEL</c> headers are ignored and no report is
    /// sent (the reports describe the requests of the user to collectors chosen by the sites).
    /// </summary>
    public NetworkErrorLoggingCache? NetworkErrorLogging { get; init; }

    /// <summary>
    /// Gets or sets the storage of the service worker registrations of the browsing contexts
    /// (<c>navigator.serviceWorker</c>), e.g. a database or a <see cref="InMemoryServiceWorkerBackend"/> shared by several
    /// browsing contexts: the registrations, and the scripts of their service workers, outlive the browsing contexts. The
    /// default is null: each browsing context created by the application has its own in-memory registrations, shared by its
    /// auxiliary browsing contexts and their workers.
    /// </summary>
    public ServiceWorkerBackend? ServiceWorkers { get; init; }

    /// <summary>
    /// Gets or sets the JavaScript engine that runs the scripts of the documents of the browsing contexts (see
    /// <see cref="Scripting.ScriptEngine"/>). The default is null: the library never executes scripts.
    /// </summary>
    /// <remarks>
    /// When an engine is set, the scripts of the documents run: the <c>script</c> elements, the event handler content
    /// attributes (e.g. <c>onclick</c>), the <c>javascript:</c> URLs and the timers. Do not use an engine with untrusted
    /// documents unless it limits the resources the scripts can use, and the <see cref="DocumentLoader"/> limits the
    /// resources they can request.
    /// </remarks>
    public Scripting.ScriptEngine? ScriptEngine { get; init; }

    /// <summary>
    /// Gets or sets the runtime that compiles and runs the WebAssembly modules of the scripts: it defines the
    /// <c>WebAssembly</c> namespace in the realms (https://webassembly.github.io/spec/js-api/). The default is null: the
    /// namespace is not defined, unless the <see cref="ScriptEngine"/> provides its own (e.g. V8). The
    /// <c>Meziantou.Framework.WebPlatform.Wasm</c> package provides a runtime (<c>WasmWebAssemblyRuntime</c>).
    /// </summary>
    /// <remarks>
    /// The WebAssembly code runs with the resources of the process: the limits of the script engine (e.g. its timeout)
    /// interrupt it, but its memories are only limited by the runtime.
    /// </remarks>
    public WebAssembly.WebAssemblyRuntime? WebAssemblyRuntime { get; init; }

    /// <summary>
    /// Gets or sets the rasterizer of the documents of the browsing contexts (see <see cref="Rendering.RenderingBackend"/>,
    /// e.g. the <c>ImagingRenderingBackend</c> of the <c>Meziantou.Framework.WebPlatform.Imaging</c> package): it turns the
    /// display lists the library paints into pixels, decodes the images and draws the canvases. The default is null: nothing
    /// is rasterized (the layout and the geometry are computed as usual), and the APIs that need pixels behave as in a user
    /// agent that does not support them (e.g. <c>canvas.getContext('2d')</c> returns null).
    /// </summary>
    /// <remarks>
    /// With a backend, the encoded bytes of the images are kept in memory so that the backend can decode them when they are
    /// painted. Nothing is painted until something asks for pixels (e.g. a screenshot): the documents are painted lazily, and
    /// painted again only when their layout, their styles or their scroll positions changed.
    /// </remarks>
    public Rendering.RenderingBackend? RenderingBackend { get; init; }

    /// <summary>
    /// Gets or sets the implementation of WebGPU of the browsing contexts and their workers (https://gpuweb.github.io/gpuweb/):
    /// it provides the adapters of <c>navigator.gpu.requestAdapter()</c> and runs the commands of their devices. The library
    /// validates the use of the API; the backend allocates the resources and runs the shaders. The default is
    /// <see cref="WebGpu.WebGpuBackend.Software"/>, which runs on the CPU. When it is null, <c>requestAdapter()</c> resolves
    /// to null. <see cref="WebPlatformFeatures.WebGpuEnabled"/> hides the API.
    /// </summary>
    public WebGpu.WebGpuBackend? WebGpuBackend { get; init; } = WebGpu.WebGpuBackend.Software;

    /// <summary>
    /// Gets or sets the media pipeline of the <c>audio</c> and <c>video</c> elements of the browsing contexts (see
    /// <see cref="Media.MediaBackend"/>): it tells which media types can be played, reads the metadata of the media resources
    /// the elements fetch and plays them. The library implements the processing model of the media elements (the resource
    /// selection, the ready states, the events, <c>play()</c>, seeking...) but never decodes audio or video by itself. The
    /// default is null: the media elements have no media resource (nothing is fetched, no media event is fired,
    /// <c>canPlayType()</c> returns the empty string and <c>play()</c> is rejected with a <c>NotSupportedError</c>).
    /// <see cref="Media.MetadataMediaBackend.Instance"/> reads the metadata of the common containers (MP4, WebM, Ogg, WAVE,
    /// MP3, FLAC, AAC) without decoding them: the elements load and play their resources, with no video frame and no audio.
    /// <see cref="Media.MediaBackend.Combine"/> combines several backends, e.g. a backend that decodes some formats and the
    /// metadata backend for the other ones. The images are decoded by <see cref="RenderingBackend"/>.
    /// </summary>
    public Media.MediaBackend? MediaBackend { get; init; }

    /// <summary>
    /// Gets or sets the capture devices of the browsing contexts (see <see cref="Media.MediaCaptureBackend"/>): the cameras and
    /// the microphones of <c>navigator.mediaDevices.getUserMedia()</c> and <c>enumerateDevices()</c>, and the screen of
    /// <c>getDisplayMedia()</c> (https://w3c.github.io/mediacapture-main/). The library implements the permissions, the
    /// device identifiers, the constraints, the tracks and the streams; the backend produces the media. The <c>camera</c> and
    /// <c>microphone</c> permissions are checked with <see cref="Permissions"/> and <see cref="RequestPermission"/>. The
    /// default is null: there is no capture device (<c>enumerateDevices()</c> returns an empty list and <c>getUserMedia()</c>
    /// is rejected with a <c>NotFoundError</c>).
    /// </summary>
    public Media.MediaCaptureBackend? MediaCapture { get; init; }

    /// <summary>
    /// Gets or sets the host hooks of the Image Capture API (https://w3c.github.io/mediacapture-image/, <c>ImageCapture</c>):
    /// <see cref="ImageCaptureOptions.Provider"/> is the photo capture of the platform (the photo capabilities, the photo
    /// settings and the photos of the tracks). The default is null: the photos are the frames of the tracks.
    /// </summary>
    public ImageCaptureOptions? ImageCapture { get; init; }

    /// <summary>
    /// Gets or sets the audio and video codecs of the browsing contexts and their workers (see
    /// <see cref="Media.MediaCodecBackend"/>): the decoders and the encoders of WebCodecs (<c>AudioDecoder</c>,
    /// <c>VideoDecoder</c>, <c>AudioEncoder</c>, <c>VideoEncoder</c>) and of <c>MediaRecorder</c>. The library implements
    /// the processing model of the codecs; the backend decodes and encodes. The default is null: there is no codec
    /// (<c>isConfigSupported()</c> resolves with <c>supported: false</c> and <c>configure()</c> closes the codec with a
    /// <c>NotSupportedError</c>).
    /// </summary>
    public Media.MediaCodecBackend? MediaCodecs { get; init; }

    /// <summary>
    /// Gets or sets the maximum size, in bytes, of the audio that <c>decodeAudioData()</c> decodes: the samples of all the
    /// channels, of 4 bytes each, before and after their resampling to the sample rate of the audio context. A small compressed
    /// file can describe hours of audio. The promise of a larger file is rejected with an <c>EncodingError</c>, before the memory
    /// is allocated. It is also the maximum size of the audio that the FLAC and PCM decoders of the library
    /// (<c>Meziantou.Framework.WebPlatform.SystemCodecs</c>) decode from one chunk of an <c>AudioDecoder</c>, which is closed with
    /// an <c>EncodingError</c>, or from one packet of a media element, which fails with <c>MEDIA_ERR_DECODE</c>. The default is the largest size of a channel of an <c>AudioBuffer</c>, about 2 GB.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative or 0.</exception>
    public long MaxDecodedAudioSize
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            field = value;
        }
    }
    = WebAudio.Decoding.AudioDecoder.DefaultMaxDecodedSize;

    /// <summary>
    /// Gets or sets whether the media elements are allowed to play without a user gesture
    /// (https://html.spec.whatwg.org/multipage/media.html#allowed-to-play): <c>play()</c> and the <c>autoplay</c> attribute.
    /// The default is <see cref="Media.MediaAutoplayPolicy.Allowed"/>.
    /// </summary>
    public Media.MediaAutoplayPolicy MediaAutoplayPolicy { get; init; }

    /// <summary>
    /// Gets or sets whether the documents navigate when their declarative refresh comes due: the <c>Refresh</c> header of
    /// their response or a <c>&lt;meta http-equiv="refresh"&gt;</c> element, e.g. <c>5; url=next.html</c>
    /// (https://html.spec.whatwg.org/multipage/semantics.html#shared-declarative-refresh-steps). The refresh comes due the
    /// given number of seconds after the document is completely loaded (measured by the clock of the
    /// <see cref="DomEventLoop"/>), and the navigation replaces the document. The default is true when
    /// <see cref="DocumentLoader"/> is set, false otherwise (the navigation would result in an error document).
    /// </summary>
    public bool DeclarativeRefreshEnabled
    {
        get => _declarativeRefreshEnabled ?? DocumentLoader is not null;
        init => _declarativeRefreshEnabled = value;
    }

    /// <summary>
    /// Gets or sets whether scripting is enabled for the documents loaded in the browsing contexts
    /// (https://html.spec.whatwg.org/multipage/webappapis.html#concept-bc-noscript). The default is true when
    /// <see cref="ScriptEngine"/> is set, false otherwise. Without a script engine, it only changes how <c>&lt;noscript&gt;</c>
    /// is parsed: the scripts never run.
    /// </summary>
    public bool ScriptingEnabled
    {
        get => _scriptingEnabled ?? ScriptEngine is not null;
        init => _scriptingEnabled = value;
    }

    /// <summary>
    /// Gets or sets whether the HTML parser speculatively fetches the resources of the rest of a document while it waits for
    /// a parsing-blocking script (https://html.spec.whatwg.org/multipage/parsing.html#speculative-html-parsing): the
    /// scripts, the images and the other resources the elements would fetch are requested from the
    /// <see cref="DocumentLoader"/> earlier (<see cref="DocumentRequest.IsSpeculative"/> is true), as a browser does. Each
    /// URL is requested speculatively once per document, and the response is not used: the parser requests the resource
    /// again when it reaches the element, so the loader should cache the responses to benefit from it. The documents
    /// whose response has the <c>Document-Policy: expect-no-linked-resources</c> header are not parsed speculatively. The
    /// default is false.
    /// </summary>
    public bool SpeculativeParsing { get; init; }

    /// <summary>
    /// Gets or sets the detector of the encoding of the HTML documents of the navigations that do not declare their
    /// encoding: no byte order mark, no <c>charset</c> in the <c>Content-Type</c> header, no <c>meta</c> element, and no
    /// same-origin container document (https://html.spec.whatwg.org/multipage/parsing.html#determining-the-character-encoding).
    /// The default is <see cref="WebPlatform.EncodingDetector.Default"/>, which guesses the legacy encodings from the
    /// content, and UTF-8 for the <c>file:</c> URLs only (as the browsers). Null disables the detection: these documents
    /// are decoded as windows-1252, as the ones whose encoding is not detected. The detector is only used for the HTML
    /// documents of the navigations: the other resources (XML documents, text files, style sheets, scripts, the responses of
    /// <c>XMLHttpRequest</c> and <c>fetch()</c>, <c>TextDecoder</c>) have the fallback encoding of their specification.
    /// </summary>
    public EncodingDetector? EncodingDetector { get; init; } = EncodingDetector.Default;

    /// <summary>
    /// Gets or sets the optional features of the web platform exposed to the scripts of the windows and of the workers, e.g.
    /// <c>new WebPlatformFeatures { WebSocketEnabled = false }</c>: the scripts see the disabled features as unsupported
    /// features, as in a browser that does not implement them. Use it to reduce what the scripts of untrusted documents can
    /// do, or to test the fallbacks of a page. The default is null: <see cref="WebPlatformFeatures.Default"/> (all the
    /// features are enabled).
    /// </summary>
    public WebPlatformFeatures? Features { get; init; }

    /// <summary>
    /// Gets or sets the preferences of the user for the speculative loads requested by the speculation rules of the documents
    /// (https://html.spec.whatwg.org/multipage/speculative-loading.html): the navigational prefetches and the prerendering.
    /// By default, the documents are prefetched and prerendered when a <see cref="DocumentLoader"/> is configured.
    /// </summary>
    public SpeculativeLoadingOptions SpeculativeLoading { get; init; } = SpeculativeLoadingOptions.Default;

    /// <summary>
    /// Gets or sets the limits of the XSLT transformations: the transformations of <see cref="XsltProcessor"/> created by the
    /// scripts of the windows, and of the XML documents whose <c>xml-stylesheet</c> processing instruction references an XSLT
    /// stylesheet. The default is <see cref="XsltOptions.Default"/>.
    /// </summary>
    public XsltOptions Xslt { get; init; } = XsltOptions.Default;

    /// <summary>The features of the browsing contexts: <see cref="Features"/>, or the default features.</summary>
    internal WebPlatformFeatures EffectiveFeatures => Features ?? WebPlatformFeatures.Default;

    /// <summary>
    /// Gets or sets the callback invoked when an exception reported to a global object (a window or a worker) is not
    /// handled: an exception thrown by a script or a callback, whose <c>error</c> event was not canceled, or a promise
    /// rejected without handler, whose <c>unhandledrejection</c> event was not canceled
    /// (https://html.spec.whatwg.org/multipage/webappapis.html#report-an-exception). It plays the role of the developer
    /// console of a browser. The callback is invoked on the thread of the event loop of the global object: the workers run
    /// on their own threads.
    /// The first argument is the context of the global object that raised it (see <see cref="CallbackContext"/>): its <see cref="CallbackContext.Global"/> is the window, the worker or the worklet, and its <see cref="CallbackContext.BrowsingContext"/> is null for a worker or a worklet.
    /// </summary>
    public Action<CallbackContext, Scripting.ScriptError>? UnhandledScriptError { get; init; }

    /// <summary>
    /// Gets or sets the callback invoked when a script of a global object (a window or a worker) prints a message with the
    /// <c>console</c> namespace (<c>console.log()</c>, <c>console.count()</c>... https://console.spec.whatwg.org/). It plays
    /// the role of the developer console of a browser. The default is null: the messages are not formatted. The callback is
    /// invoked on the thread of the event loop of the global object: the workers run on their own threads.
    /// The first argument is the context of the global object that raised it (see <see cref="CallbackContext"/>): its <see cref="CallbackContext.Global"/> is the window, the worker or the worklet, and its <see cref="CallbackContext.BrowsingContext"/> is null for a worker or a worklet.
    /// </summary>
    public Action<CallbackContext, Scripting.ConsoleMessage>? ConsoleMessage { get; init; }

    /// <summary>
    /// Gets or sets the callback invoked when a content security policy is violated (the policies of the
    /// <c>Content-Security-Policy</c> and <c>Content-Security-Policy-Report-Only</c> headers and of the <c>meta</c> elements, including
    /// the Trusted Types directives), whatever the disposition of the policy: see
    /// <see cref="ContentSecurityPolicyViolationReport.Disposition"/>. It is invoked with the <c>securitypolicyviolation</c> event, in the
    /// task that fires it, so it plays the role of the developer console of a browser. The callback is invoked on the thread of the
    /// event loop of the global object: the workers run on their own threads. It is not invoked for a document without browsing context.
    /// The first argument is the context of the global object that raised it (see <see cref="CallbackContext"/>): its <see cref="CallbackContext.Global"/> is the window, the worker or the worklet, and its <see cref="CallbackContext.BrowsingContext"/> is null for a worker or a worklet.
    /// </summary>
    public Action<CallbackContext, ContentSecurityPolicyViolationReport>? ContentSecurityPolicyViolation { get; init; }

    /// <summary>
    /// Gets or sets the callback invoked when the library creates a browsing context that uses these options: a nested
    /// browsing context (the content navigable of an <c>iframe</c>, <c>frame</c>, <c>object</c> or <c>embed</c> element, see
    /// <see cref="BrowsingContext.Parent"/>) or an auxiliary browsing context (<c>window.open()</c>, a <c>_blank</c> target, see
    /// <see cref="BrowsingContext.IsAuxiliary"/>). It is invoked once the browsing context is attached to its parent or to its
    /// opener, with its initial <c>about:blank</c> document. It is not invoked for the browsing contexts created by the
    /// application. The callback is invoked on the thread of the event loop.
    /// The first argument is the context of the new browsing context (see <see cref="CallbackContext"/>): its <see cref="CallbackContext.BrowsingContext"/> is never null.
    /// </summary>
    public Action<CallbackContext>? BrowsingContextCreated { get; init; }

    /// <summary>
    /// Gets or sets the callback invoked when a browsing context that uses these options is destroyed: a nested browsing
    /// context whose container is removed, a top-level browsing context closed by <c>window.close()</c> or disposed by the
    /// application (<see cref="BrowsingContext.Dispose"/>). Its documents are unloaded. The callback is invoked on the thread
    /// of the event loop.
    /// The first argument is the context of the browsing context (see <see cref="CallbackContext"/>): its <see cref="CallbackContext.BrowsingContext"/> is never null.
    /// </summary>
    public Action<CallbackContext>? BrowsingContextDestroyed { get; init; }

    /// <summary>
    /// Gets or sets the callback invoked when a document becomes the active document of a browsing context that uses these
    /// options: the end of a navigation (a document is created, including the error document of a navigation whose response
    /// is a network error, see <see cref="Document.IsNetworkErrorDocument"/>), or a traversal of the session history that loads
    /// a document. It is not invoked for the initial <c>about:blank</c> document of a new browsing context. The callback is
    /// invoked on the thread of the event loop, before the document is parsed.
    /// The first argument is the context of the browsing context (see <see cref="CallbackContext"/>): its <see cref="CallbackContext.BrowsingContext"/> is never null.
    /// </summary>
    public Action<CallbackContext, Document>? DocumentActivated { get; init; }

    /// <summary>
    /// Gets or sets the callback invoked when the URL of the active document of a browsing context that uses these options
    /// changes without a new document (https://html.spec.whatwg.org/multipage/browsing-the-web.html#navigate-to-a-fragment): a
    /// navigation to a fragment, <c>history.pushState()</c> or <c>history.replaceState()</c>, a traversal of the session history
    /// within the document. The callback is invoked on the thread of the event loop.
    /// The first argument is the context of the browsing context (see <see cref="CallbackContext"/>): its <see cref="CallbackContext.BrowsingContext"/> is never null.
    /// </summary>
    public Action<CallbackContext>? SameDocumentNavigated { get; init; }

    /// <summary>
    /// Gets or sets the callback invoked when a browsing context that uses these options downloads a resource
    /// (https://html.spec.whatwg.org/multipage/links.html#downloading-resources): the response of a navigation whose
    /// <c>Content-Disposition</c> is <c>attachment</c> or whose computed MIME type is <c>application/octet-stream</c> (the
    /// active document stays), or the resource of a hyperlink with a
    /// <c>download</c> attribute, fetched by <see cref="DocumentLoader"/>. The downloads of the documents sandboxed without
    /// <c>allow-downloads</c> are blocked. When null, the downloads are ignored: the hyperlinks with a <c>download</c>
    /// attribute fetch nothing, and the rest of the body of an <c>attachment</c> response is not read. The callback is
    /// invoked on the thread of the event loop.
    /// The first argument is the context of the browsing context (see <see cref="CallbackContext"/>): its <see cref="CallbackContext.BrowsingContext"/> is never null.
    /// </summary>
    public Action<CallbackContext, Download>? DownloadStarted { get; init; }

    /// <summary>
    /// Gets or sets the callback that shows the simple dialogs of the windows
    /// (https://html.spec.whatwg.org/multipage/timers-and-user-prompts.html#simple-dialogs): <c>alert()</c>, <c>confirm()</c>,
    /// <c>prompt()</c>, and the prompt of a <c>beforeunload</c> event that is canceled by a document that has sticky activation
    /// (the user is asked to confirm that the document is unloaded). The script waits for the result: the callback blocks the
    /// event loop until the user answers. The default is null: no dialog is shown, <c>confirm()</c> returns false,
    /// <c>prompt()</c> returns null and the documents are unloaded.
    /// The first argument is the context of the window (see <see cref="CallbackContext"/>): its <see cref="CallbackContext.Window"/> is never null.
    /// </summary>
    public Func<CallbackContext, UserPrompt, UserPromptResult>? UserPromptHandler { get; init; }

    /// <summary>
    /// Gets or sets the callback invoked when the file picker of an <c>input</c> element of type <c>file</c> is shown (the
    /// activation of the element, or <c>showPicker()</c>). The host lets the user choose files, and sets them with
    /// <see cref="HtmlInputElement.Files"/> (then fires the <c>input</c> and <c>change</c> events). The callback is invoked on
    /// the thread of the event loop. The default is null: the file picker closes at once, without file.
    /// The first argument is the context of the window of the element (see <see cref="CallbackContext"/>): its <see cref="CallbackContext.Window"/> is never null.
    /// </summary>
    public Action<CallbackContext, HtmlInputElement>? ShowFilePicker { get; init; }

    /// <summary>
    /// Gets or sets the preferred languages of the user, as BCP 47 language tags, in order of preference: <c>navigator.language</c>
    /// and <c>navigator.languages</c> of the windows and of the workers, the <c>Accept-Language</c> header of the requests that do
    /// not set one, and the languages that the <c>systemLanguage</c> attribute of the SVG elements matches (their primary language
    /// subtags are compared). The default is null: <c>en-US</c> and <c>en</c>, and the requests have no <c>Accept-Language</c>
    /// header (the <see cref="DocumentLoader"/> may add one).
    /// </summary>
    public IReadOnlyList<string>? Languages { get; init; }

    /// <summary>
    /// Gets or sets the clock of the timers of the windows (<c>setTimeout()</c>, <c>requestAnimationFrame()</c>...) and of
    /// <c>performance.now()</c>: it is set as the <see cref="DomEventLoop.TimeProvider"/> of the event loop of the thread
    /// when the browsing context is created. Use a fake clock (e.g. <c>FakeTimeProvider</c>) to run the timers without
    /// waiting. The default is null: the clock of the event loop (<see cref="TimeProvider.System"/> by default).
    /// </summary>
    public TimeProvider? TimeProvider { get; init; }

    /// <summary>
    /// Gets or sets the generator of the random values of the pages that are not used for security: the CSS <c>random()</c>
    /// and <c>random-item()</c> functions, <c>Math.random()</c> in the windows and the workers (with
    /// <c>JavaScriptScriptEngine</c>), the order of the entries of <c>performance.measureUserAgentSpecificMemory()</c>,
    /// the first <c>interactionId</c> of the Event Timing API and the sampling of the network error reports. Use a seeded
    /// generator (e.g. <c>new Random(42)</c>) to get the same values on every run. The cryptography APIs
    /// (<c>crypto.getRandomValues()</c>, <c>crypto.randomUUID()</c>, <c>crypto.subtle</c>) never use it: they always use a
    /// cryptographically secure generator. The generator is called under a lock on the instance, as the workers run on other
    /// threads: the values are drawn from one sequence, in an order that depends on the scheduling of the threads. The
    /// default is null: <see cref="System.Random.Shared"/>.
    /// </summary>
    public Random? Random { get; init; }

    /// <summary>
    /// Gets or sets the virtual viewport and the preferences of the user the media queries and the viewport-relative lengths
    /// of the computed styles (<see cref="Window.GetComputedStyle"/>) are evaluated against. The default is
    /// <see cref="ViewportOptions.Default"/> (800x600 CSS pixels).
    /// </summary>
    public ViewportOptions? Viewport { get; init; }

    /// <summary>
    /// Gets or sets the user agent string of the browsing contexts, as the <c>userAgent</c> option of Playwright:
    /// <c>navigator.userAgent</c> (and <c>appVersion</c>) of the windows and of the workers, the user agent of the reports, and
    /// the <c>User-Agent</c> header of the requests that do not set one. The default is null: <see cref="Navigator.DefaultUserAgent"/>,
    /// and the requests have no <c>User-Agent</c> header (the <see cref="DocumentLoader"/> may add one).
    /// </summary>
    public string? UserAgent { get; init; }

    /// <summary>The user agent string of the browsing contexts: <see cref="UserAgent"/>, or <see cref="Navigator.DefaultUserAgent"/>.</summary>
    internal string EffectiveUserAgent => UserAgent ?? Navigator.DefaultUserAgent;

    /// <summary>The preferred languages of the user when <see cref="Languages"/> is not set.</summary>
    internal static readonly string[] DefaultLanguages = ["en-US", "en"];

    /// <summary>The preferred languages of the user: <see cref="Languages"/>, or <c>en-US</c> and <c>en</c>.</summary>
    internal IReadOnlyList<string> EffectiveLanguages => Languages is { Count: > 0 } languages ? languages : DefaultLanguages;

    /// <summary>
    /// The value of the <c>Accept-Language</c> header of the languages, as Chromium serializes it: the first language, then the
    /// next ones with a quality that decreases by 0.1 (e.g. <c>fr-FR,fr;q=0.9,en;q=0.8</c>).
    /// </summary>
    internal static string GetAcceptLanguage(IReadOnlyList<string> languages)
    {
        var builder = new StringBuilder();
        for (var i = 0; i < languages.Count; i++)
        {
            if (i > 0)
            {
                builder.Append(',');
            }

            builder.Append(languages[i]);
            if (i > 0)
            {
                var quality = Math.Max(1, 10 - i);
                builder.Append(";q=0.").Append(quality.ToString(CultureInfo.InvariantCulture));
            }
        }

        return builder.ToString();
    }

    /// <summary>
    /// Gets or sets the callback called when the documents of a top-level browsing context are about to be displayed
    /// fullscreen (https://fullscreen.spec.whatwg.org/#dom-element-requestfullscreen, "resize the viewport"), with the
    /// options of <see cref="Element.RequestFullscreen"/>. The host of a window makes it fullscreen and returns the size of
    /// the viewport while fullscreen (the dimensions of the screen), or null to keep the size of the viewport. The default
    /// is null: the viewport keeps its size (<see cref="Viewport"/>), and the fullscreen element fills it (the
    /// <c>:fullscreen</c> rules of the user agent style sheet).
    /// The first argument is the context of the top-level browsing context (see <see cref="CallbackContext"/>): its <see cref="CallbackContext.BrowsingContext"/> is never null.
    /// </summary>
    public Func<CallbackContext, FullscreenOptions, FullscreenViewportSize?>? EnterFullscreen { get; init; }

    /// <summary>
    /// Gets or sets the callback called when the documents of a top-level browsing context are no longer displayed
    /// fullscreen (https://fullscreen.spec.whatwg.org/#exit-fullscreen): the viewport gets the size of
    /// <see cref="Viewport"/> back. The default is null.
    /// The first argument is the context of the top-level browsing context (see <see cref="CallbackContext"/>): its <see cref="CallbackContext.BrowsingContext"/> is never null.
    /// </summary>
    public Action<CallbackContext>? ExitFullscreen { get; init; }

    /// <summary>
    /// Gets or sets the callback called when an element of a document of a top-level browsing context requests the pointer
    /// lock (https://w3c.github.io/pointerlock/#dom-element-requestpointerlock, "process the lock request"), with the options
    /// of <see cref="Element.RequestPointerLock"/>: the host hides its cursor and reads the movements of its mouse
    /// (<see cref="PointerInput.MoveBy"/>), without the adjustments of the platform when
    /// <see cref="PointerLockOptions.UnadjustedMovement"/> is set, and returns true; it returns false when it cannot or does
    /// not want to lock the pointer (the request fails with a <c>NotSupportedError</c>). The default is null: the pointer is
    /// locked (a host without cursor has nothing to do, and the movements it injects are not adjusted).
    /// The first argument is the context of the top-level browsing context (see <see cref="CallbackContext"/>): its <see cref="CallbackContext.BrowsingContext"/> is never null.
    /// </summary>
    public Func<CallbackContext, PointerLockOptions, bool>? RequestPointerLock { get; init; }

    /// <summary>
    /// Gets or sets the callback called when the pointer lock of a top-level browsing context is exited
    /// (https://w3c.github.io/pointerlock/#dfn-exit-pointer-lock): the host displays its cursor again, at the position of the
    /// mouse (<see cref="UserInput.Mouse"/>). The default is null.
    /// The first argument is the context of the top-level browsing context (see <see cref="CallbackContext"/>): its <see cref="CallbackContext.BrowsingContext"/> is never null.
    /// </summary>
    public Action<CallbackContext>? ExitPointerLock { get; init; }

    /// <summary>
    /// Gets or sets the system clipboard of the browsing contexts: the data copied by the copy and cut actions and by
    /// <c>navigator.clipboard</c>, read by the paste action and by <c>navigator.clipboard</c>
    /// (https://w3c.github.io/clipboard-apis/). The default is null: the browsing contexts share an in-memory clipboard,
    /// created with the first browsing context. Set it to observe or simulate what the user copies, or to use the
    /// clipboard of the operating system (see <see cref="SystemClipboard"/>).
    /// </summary>
    public SystemClipboard? Clipboard { get; init; }

    /// <summary>
    /// Gets or sets the callback that decides whether a document may read or write the system clipboard
    /// (https://w3c.github.io/clipboard-apis/#permissions): <c>navigator.clipboard</c> and the copy, cut and paste commands of
    /// <c>document.execCommand()</c>. It plays the role of the permission prompt of a browser; there is no user activation,
    /// so the access never requires a user gesture. The default is null: all the documents are allowed. Deny the access to
    /// untrusted documents when <see cref="Clipboard"/> is the clipboard of the operating system.
    /// The first argument is the context of the window (see <see cref="CallbackContext"/>): its <see cref="CallbackContext.Window"/> is never null, and <see cref="CallbackContext.Document"/> is the document that accesses the clipboard.
    /// </summary>
    /// <remarks>
    /// The asynchronous clipboard API is only available to the documents of a secure context that have the focus, and the
    /// copy, cut and paste actions triggered by the user are always allowed.
    /// </remarks>
    public Func<CallbackContext, ClipboardAccess, bool>? ClipboardPermission { get; init; }

    /// <summary>
    /// Gets or sets whether the fonts installed on the machine can be used: a <c>font-family</c> and a <c>local()</c> source
    /// of <c>@font-face</c> can name them, as in a browser. The default is false: the documents only use the fonts bundled
    /// with the library (Tinos, Arimo, Cousine, STIX Two Math and Ahem) and their web fonts, so that the layout is the same
    /// on every machine.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The installed fonts are found in the font directories of the operating system (Windows, macOS, and the
    /// configuration of fontconfig on Linux), once per process: a font installed later is not seen. Only the names and the
    /// styles of the fonts are read to match them, and a font file is read when one of its faces is used.
    /// </para>
    /// <para>
    /// The bundled fonts keep their names: <c>Arimo</c> and <c>Tinos</c> are always the bundled fonts, and the generic
    /// families (<c>serif</c>, <c>sans-serif</c>, <c>monospace</c>, <c>math</c>) still use them, with the metrics of the
    /// default fonts of the browsers.
    /// </para>
    /// </remarks>
    public bool UseSystemFonts { get; init; }

    /// <summary>
    /// Gets or sets the fonts installed in addition to the bundled fonts: families that <c>font-family</c> and
    /// <c>local()</c> can name, and fonts of the installed font fallback for the scripts that the bundled fonts do not cover
    /// (see <see cref="Css.Fonts.InstalledFontCollection"/>). The default is null: the installed fonts are the bundled fonts,
    /// and the fonts of the machine when <see cref="UseSystemFonts"/> is set. When it is set, it replaces the fonts of the machine.
    /// </summary>
    /// <remarks>
    /// Internal: it is used by the runner of the web-platform-tests, whose tests need the fonts of the CSS test suite to be
    /// installed and fonts with glyphs for the scripts of their texts.
    /// </remarks>
    internal Css.Fonts.InstalledFontCollection? InstalledFonts { get; init; }

    /// <summary>
    /// Gets or sets the callback invoked once the <c>DOMContentLoaded</c> event of a document of the browsing contexts was fired
    /// (<c>"DOMContentLoaded"</c>), and once its <c>load</c> event was fired at its window (<c>"load"</c>), each time they are
    /// fired (a document opened again by <c>document.open()</c> fires them again).
    /// </summary>
    /// <remarks>
    /// Internal: it is used by the DevTools protocol server, whose lifecycle events must survive <c>document.open()</c> (which
    /// removes the event listeners of the document and of its window).
    /// </remarks>
    internal Action<Document, string>? LifecycleEventFired { get; init; }

    /// <summary>
    /// Gets the maximum number of dedicated and shared workers that run at the same time in a browsing context group (each
    /// worker has its own thread). The default is <see cref="DefaultMaxWorkers"/>: as in Firefox, which runs at most 512
    /// workers per site. A worker created beyond it fails: an <c>error</c> event is fired at the worker object.
    /// </summary>
    /// <remarks>Internal: the tests use a smaller limit.</remarks>
    internal int MaxWorkers { get; init; } = DefaultMaxWorkers;

    /// <summary>The default of <see cref="MaxWorkers"/>.</summary>
    internal const int DefaultMaxWorkers = 512;

    /// <summary>The system clipboard of the browsing contexts: <see cref="Clipboard"/>, or the in-memory clipboard of the options.</summary>
    internal SystemClipboard EffectiveClipboard => Clipboard ?? LazyInitializer.EnsureInitialized(ref _defaultClipboard);

    /// <summary>
    /// Gets or sets the permissions that the user gave to the origins, read by <c>navigator.permissions.query()</c> (see
    /// <see cref="PermissionStore"/>). The default is null: the browsing contexts that use these options share a store in
    /// which every permission is <see cref="PermissionState.Prompt"/> until it is set.
    /// </summary>
    public PermissionStore? Permissions { get; init; }

    /// <summary>The permission store of the browsing contexts: <see cref="Permissions"/>, or the store of the options.</summary>
    internal PermissionStore EffectivePermissions => Permissions ?? LazyInitializer.EnsureInitialized(ref _defaultPermissions);

    /// <summary>
    /// Gets or sets the callback that asks the user for a permission (https://w3c.github.io/permissions/#dfn-request-permission-to-use),
    /// with the name of the powerful feature (e.g. <c>geolocation</c>, <c>notifications</c>): it plays the role of the
    /// permission prompt of a browser. It is only called when the state of the permission in <see cref="Permissions"/> is
    /// <see cref="PermissionState.Prompt"/>; the answer (<see cref="PermissionState.Granted"/> or
    /// <see cref="PermissionState.Denied"/>) is stored in the permission store for the top-level origin, so the user is
    /// asked once. The callback blocks the event loop until the user answers. The default is null: the requests are
    /// denied, and nothing is stored (as when the user dismisses the prompt).
    /// The first argument is the context of the global object that requests the permission (see <see cref="CallbackContext"/>).
    /// </summary>
    public Func<CallbackContext, string, PermissionState>? RequestPermission { get; init; }

    /// <summary>
    /// Gets or sets the callback that shares data with a target chosen by the user (https://w3c.github.io/web-share/,
    /// <c>navigator.share()</c>), e.g. the share sheet of the operating system. It returns true when the data is shared, and
    /// false when the user cancels (the promise is rejected with an <c>AbortError</c>). The library checks the document
    /// (a secure context, fully active, allowed by the <c>web-share</c> permissions policy, with a transient activation)
    /// and validates the data before calling it. The callback is invoked on the thread of the event loop; the share
    /// completes when the returned task completes. The default is null: there is no share target, so
    /// <c>navigator.share()</c> is rejected with an <c>AbortError</c> (<c>navigator.canShare()</c> still validates the data).
    /// The first argument is the context of the window (see <see cref="CallbackContext"/>): its <see cref="CallbackContext.Window"/> is never null.
    /// </summary>
    public Func<CallbackContext, ShareRequest, ValueTask<bool>>? Share { get; init; }

    /// <summary>
    /// Gets or sets the callback that vibrates the device (https://w3c.github.io/vibration/, <c>navigator.vibrate()</c>), with
    /// the normalized pattern: the durations alternate between the vibrations and the pauses, starting with a vibration.
    /// An empty pattern cancels the current vibration; it is also used when the document becomes hidden. The callback is
    /// invoked on the thread of the event loop, and must not block it. The default is null: nothing vibrates, and
    /// <c>navigator.vibrate()</c> returns true (as a device without vibration hardware).
    /// The first argument is the context of the window (see <see cref="CallbackContext"/>): its <see cref="CallbackContext.Window"/> is never null.
    /// </summary>
    public Action<CallbackContext, IReadOnlyList<TimeSpan>>? Vibrate { get; init; }

    /// <summary>
    /// Gets or sets the callback that receives the notifications that the pages send to the assistive technologies with
    /// <c>ariaNotify()</c> (https://w3c.github.io/aria/#ARIANotifyMixin): the text to announce, its priority, and the element
    /// or the document that sent it. The callback is invoked on the thread of the event loop, and must not block it. The
    /// default is null: the notifications are ignored, as when no assistive technology is running.
    /// The first argument is the context of the window (see <see cref="CallbackContext"/>): its <see cref="CallbackContext.Window"/> is never null.
    /// </summary>
    public Action<CallbackContext, AriaNotification>? AriaNotification { get; init; }

    /// <summary>
    /// Gets or sets the source of the positions of the device (https://w3c.github.io/geolocation/,
    /// <c>navigator.geolocation</c>), e.g. a <see cref="GeolocationProvider"/> whose <see cref="GeolocationProvider.Position"/>
    /// is set by the application, or a subclass that reads the location of the operating system. The library checks the
    /// <c>geolocation</c> permission (see <see cref="Permissions"/> and <see cref="RequestPermission"/>) and the permissions
    /// policy, and handles the timeouts, the cached positions and the watches. A provider can be shared by several browsing
    /// contexts. The default is null: the position is unavailable (<c>POSITION_UNAVAILABLE</c>).
    /// </summary>
    public GeolocationProvider? Geolocation { get; init; }

    /// <summary>
    /// Gets or sets the callback that shows a notification to the user (https://notifications.spec.whatwg.org/,
    /// <c>new Notification()</c>, or the persistent notifications of <c>registration.showNotification()</c>), once the
    /// <c>notifications</c> permission is granted (see <see cref="Permissions"/> and <see cref="RequestPermission"/>): its
    /// properties are the title, the body, the icon, the actions... The host calls <see cref="Notification.Click()"/> (or
    /// <see cref="Notification.Click(string)"/> for an action) when the user activates it and <see cref="Notification.Dismiss"/>
    /// when the user closes it. The callback is invoked on the thread of the event loop of the global object that shows the
    /// notification, before the <c>show</c> event is fired. The default is null: the notifications are not displayed, but they
    /// behave as if they were (the <c>show</c> event is fired).
    /// The first argument is the context of the global object that created the notification (see <see cref="CallbackContext"/>): its <see cref="CallbackContext.Global"/> is the window or the worker, and its <see cref="CallbackContext.BrowsingContext"/> is null for a worker.
    /// </summary>
    public Action<CallbackContext, Notification>? ShowNotification { get; init; }

    /// <summary>
    /// Gets or sets the callback that removes a notification shown by <see cref="ShowNotification"/>: the script called
    /// <c>close()</c>, a new notification with the same tag replaces it, or the service worker registration of a persistent
    /// notification is unregistered. It is not called when the host closes the notification itself (<see cref="Notification.Dismiss"/>).
    /// The callback is invoked on the thread of the event loop of the global object that closes the notification (the event
    /// loop of the browsing context group for an unregistration).
    /// The default is null.
    /// The first argument is the context of the global object that created the notification (see <see cref="CallbackContext"/>): its <see cref="CallbackContext.Global"/> is the window or the worker, and its <see cref="CallbackContext.BrowsingContext"/> is null for a worker.
    /// </summary>
    public Action<CallbackContext, Notification>? CloseNotification { get; init; }

    /// <summary>
    /// Gets or sets the host hooks of the Push API (https://w3c.github.io/push-api/, <c>registration.pushManager</c>):
    /// <see cref="PushOptions.Subscribe"/> creates the subscriptions with the push service of the application, which delivers
    /// the messages with <see cref="PushSubscriptionRequest.Deliver"/>. The default is null: the subscriptions fail with an
    /// <c>AbortError</c>.
    /// </summary>
    public PushOptions? Push { get; init; }

    /// <summary>
    /// Gets or sets the host hooks of the Badging API (https://w3c.github.io/badging/, <c>navigator.setAppBadge()</c> and
    /// <c>navigator.clearAppBadge()</c>): <see cref="BadgingOptions.SetBadge"/> shows the badge of the application. The
    /// default is null: the badge is not shown anywhere, and the promises are resolved.
    /// </summary>
    public BadgingOptions? Badging { get; init; }

    /// <summary>
    /// Gets or sets the host hooks of the Battery Status API (https://w3c.github.io/battery/, <c>navigator.getBattery()</c>):
    /// <see cref="BatteryStatusOptions.Provider"/> is the source of the battery status. The default is null: the
    /// <c>BatteryManager</c> reports a fully charged battery that is plugged in (as a user agent that cannot report the
    /// battery status).
    /// </summary>
    public BatteryStatusOptions? BatteryStatus { get; init; }

    /// <summary>
    /// Gets or sets the host hooks of the Web NFC API (https://w3c-cg.github.io/web-nfc/, <c>NDEFReader</c>):
    /// <see cref="WebNfcOptions.Provider"/> is the NFC adapter of the device, which reads and writes the tags. The <c>nfc</c>
    /// permission is checked with <see cref="Permissions"/> and <see cref="RequestPermission"/>. The default is null: the
    /// device has no NFC adapter, so the readers fail with a <c>NotSupportedError</c>.
    /// </summary>
    public WebNfcOptions? Nfc { get; init; }

    /// <summary>
    /// Gets or sets the host hooks of WebRTC (https://w3c.github.io/webrtc-pc/, <c>RTCPeerConnection</c>):
    /// <see cref="WebRtcOptions.Provider"/> connects the connections of the pages to the peers that are not in the process.
    /// The default is null: the connections of the process connect to each other, and a connection whose remote peer is not
    /// in the process does not connect (its ICE transport stays <c>new</c>).
    /// </summary>
    public WebRtcOptions? WebRtc { get; init; }

    /// <summary>
    /// Gets or sets the host hooks of the Screen Wake Lock API (https://w3c.github.io/screen-wake-lock/,
    /// <c>navigator.wakeLock</c>): <see cref="WakeLockOptions.Acquire"/> and <see cref="WakeLockOptions.Release"/> keep the
    /// screen on. The <c>screen-wake-lock</c> permission is checked with <see cref="Permissions"/> and
    /// <see cref="RequestPermission"/>. The default is null: nothing is kept on, but the documents get their locks.
    /// </summary>
    public WakeLockOptions? WakeLock { get; init; }

    /// <summary>
    /// Gets or sets the host hooks of the Web Speech API (https://webaudio.github.io/web-speech-api/): <see cref="SpeechOptions.Speak"/>
    /// speaks the utterances of <c>speechSynthesis</c>, and <see cref="SpeechOptions.Recognize"/> recognizes the speech of the
    /// user. The default is null: the utterances are silent, and the recognition fails.
    /// </summary>
    public SpeechOptions? Speech { get; init; }

    /// <summary>
    /// Gets or sets the host hooks of the Keyboard Lock API (https://wicg.github.io/keyboard-lock/, <c>navigator.keyboard.lock()</c>):
    /// <see cref="KeyboardLockOptions.Lock"/> and <see cref="KeyboardLockOptions.Unlock"/> capture the keys that the system
    /// or the browser handle. The default is null: no key is captured, but the promises are resolved.
    /// </summary>
    public KeyboardLockOptions? KeyboardLock { get; init; }

    /// <summary>
    /// Gets or sets the host hooks of the sensor APIs (https://w3c.github.io/sensors/, <c>Accelerometer</c>, <c>Gyroscope</c>,
    /// <c>Magnetometer</c>, <c>AmbientLightSensor</c>, the orientation sensors, etc.) and of the device orientation and
    /// motion events (https://w3c.github.io/deviceorientation/): <see cref="DeviceSensorsOptions.Provider"/> holds the
    /// sensors of the device, whose readings are pushed by the application. The permissions of the sensors are checked with
    /// <see cref="Permissions"/> and <see cref="RequestPermission"/>. The default is null: the device has no sensor, so the
    /// sensor objects fail to start with a <c>NotReadableError</c>, and the events are fired once with null values.
    /// </summary>
    public DeviceSensorsOptions? Sensors { get; init; }

    /// <summary>
    /// Gets or sets the host hooks of the Keyboard Map API (https://wicg.github.io/keyboard-map/, <c>navigator.keyboard.getLayoutMap()</c>):
    /// <see cref="KeyboardMapOptions.Provider"/> is the source of the keyboard layout. The default is null: the layout is US
    /// QWERTY, and it never changes.
    /// </summary>
    public KeyboardMapOptions? KeyboardMap { get; init; }

    /// <summary>
    /// Gets or sets the host hooks of the Media Session API (https://w3c.github.io/mediasession/, <c>navigator.mediaSession</c>):
    /// <see cref="MediaSessionOptions.SessionChanged"/> receives the metadata, the playback state, the position state and the
    /// action handlers of the pages, to show them in media controls, and <see cref="MediaSessionOptions.ArtworkFetched"/> the
    /// image of the artwork. The default is null: the media session is shown nowhere.
    /// </summary>
    public MediaSessionOptions? MediaSession { get; init; }

    /// <summary>
    /// Gets or sets the host hooks of the Compute Pressure API (https://w3c.github.io/compute-pressure/, <c>PressureObserver</c>):
    /// <see cref="ComputePressureOptions.Provider"/> is the source of the pressure states of the device. The default is
    /// null: the <c>cpu</c> source is supported, but it reports no state (the observers are never called).
    /// </summary>
    public ComputePressureOptions? ComputePressure { get; init; }

    /// <summary>
    /// Gets or sets the host hooks of the Idle Detection API (https://wicg.github.io/idle-detection/, <c>IdleDetector</c>):
    /// <see cref="IdleDetectionOptions.Provider"/> is the source of the idle state of the user and of the screen. The
    /// <c>idle-detection</c> permission is checked with <see cref="Permissions"/> and <see cref="RequestPermission"/>. The
    /// default is null: the user is active and the screen is unlocked.
    /// </summary>
    public IdleDetectionOptions? IdleDetection { get; init; }

    /// <summary>
    /// Gets or sets the host hooks of the Device Posture API (https://w3c.github.io/device-posture/, <c>navigator.devicePosture</c>
    /// and the <c>device-posture</c> media feature): <see cref="DevicePostureOptions.Provider"/> is the source of the posture
    /// of the device. The default is null: the posture is <see cref="DevicePostureType.Continuous"/>.
    /// </summary>
    public DevicePostureOptions? DevicePosture { get; init; }

    /// <summary>
    /// Gets or sets the host hooks of the Gamepad API (https://w3c.github.io/gamepad/, <c>navigator.getGamepads()</c> and the
    /// <c>gamepadconnected</c> and <c>gamepaddisconnected</c> events): <see cref="GamepadOptions.Provider"/> lists the
    /// connected gamepads and their inputs, and plays their haptic effects. The default is null: no gamepad is connected.
    /// </summary>
    public GamepadOptions? Gamepads { get; init; }

    /// <summary>
    /// Gets or sets the host hooks of WebUSB (https://usb.spec.whatwg.org/, <c>navigator.usb</c> in the windows and the
    /// workers): <see cref="UsbOptions.Provider"/> lists the connected USB devices, stores the devices each origin is allowed
    /// to use, and plays the role of the device chooser of <c>requestDevice()</c>. The default is null: no USB device is
    /// connected.
    /// </summary>
    public UsbOptions? Usb { get; init; }

    /// <summary>
    /// Gets or sets the host hooks of Web Bluetooth (https://bluetooth.spec.whatwg.org/, <c>navigator.bluetooth</c>):
    /// <see cref="BluetoothOptions.Provider"/> is the Bluetooth adapter and its nearby devices, stores the devices each origin
    /// is allowed to use, and plays the role of the device chooser of <c>requestDevice()</c>. The default is null: the machine
    /// has no Bluetooth adapter.
    /// </summary>
    public BluetoothOptions? Bluetooth { get; init; }

    /// <summary>
    /// Gets or sets the host hooks of the Window Management API (https://w3c.github.io/window-management/, <c>window.screen</c>,
    /// <c>window.getScreenDetails()</c> and the fullscreen requests on a screen): <see cref="ScreenOptions.Provider"/> lists
    /// the screens of the device and their arrangement. The <c>window-management</c> permission is checked with
    /// <see cref="Permissions"/> and <see cref="RequestPermission"/>. The default is null: the device has one screen, the
    /// size of the viewport.
    /// </summary>
    public ScreenOptions? Screens { get; init; }

    /// <summary>
    /// Gets or sets the host hooks of the Web Serial API (https://serial.spec.whatwg.org/, <c>navigator.serial</c> in the
    /// windows and the dedicated workers): <see cref="WebSerialOptions.Provider"/> lists the serial ports, stores the ports each
    /// origin is allowed to use, and plays the role of the port chooser of <c>requestPort()</c>. The default is null: there is
    /// no serial port.
    /// </summary>
    public WebSerialOptions? Serial { get; init; }

    /// <summary>
    /// Gets or sets the host hooks of WebHID (https://hid.spec.whatwg.org/, <c>navigator.hid</c> in the windows, the dedicated
    /// workers and the service workers): <see cref="HidOptions.Provider"/> lists the HID devices, stores the devices each origin
    /// is allowed to use, and plays the role of the device chooser of <c>requestDevice()</c>. The default is null: no HID device
    /// is connected.
    /// </summary>
    public HidOptions? Hid { get; init; }

    /// <summary>
    /// Gets or sets the host hooks of the Web MIDI API (https://webaudio.github.io/web-midi-api/, <c>navigator.requestMIDIAccess()</c>):
    /// <see cref="WebMidiOptions.Provider"/> lists the MIDI input and output ports, and receives and sends their messages. The
    /// <c>midi</c> permission is checked with <see cref="Permissions"/> and <see cref="RequestPermission"/>. The default is
    /// null: there is no MIDI port.
    /// </summary>
    public WebMidiOptions? Midi { get; init; }

    /// <summary>
    /// Gets or sets the host hooks of the Presentation API (https://w3c.github.io/presentation-api/, <c>navigator.presentation</c>
    /// and <c>PresentationRequest</c>): <see cref="PresentationOptions.Provider"/> lists the presentation displays and plays the
    /// role of the display chooser of <c>start()</c>, and <see cref="PresentationOptions.Receiver"/> makes the top-level
    /// browsing contexts receiving browsing contexts. The default is null: there is no presentation display.
    /// </summary>
    public PresentationOptions? Presentation { get; init; }

    /// <summary>
    /// Gets or sets the host hooks of the Contact Picker API (https://w3c.github.io/contact-picker/, <c>navigator.contacts</c>):
    /// <see cref="ContactsOptions.Provider"/> is the contacts source of the user and plays the role of the contact picker. The
    /// default is null: no contact property is supported.
    /// </summary>
    public ContactsOptions? Contacts { get; init; }

    /// <summary>
    /// Gets or sets the host hooks of the Web Authentication API (https://w3c.github.io/webauthn/, <c>navigator.credentials</c>
    /// and <c>PublicKeyCredential</c>): <see cref="WebAuthenticationOptions.Authenticators"/> are the virtual authenticators
    /// available to the documents. The default is null: no authenticator is available.
    /// </summary>
    public WebAuthenticationOptions? WebAuthentication { get; init; }

    /// <summary>
    /// Gets or sets the user interface of the user agent (see <see cref="UserAgentUIBackend"/>): the prompts that the APIs show to
    /// the user (the credential and account choosers, the payment sheet, the secure payment confirmation, the digital
    /// credential requests), which the backend shows and answers. The default is null: every prompt behaves as if the user
    /// dismissed it.
    /// </summary>
    public UserAgentUIBackend? UserAgentUI { get; init; }

    /// <summary>
    /// Gets or sets the host hooks of the Screen Orientation API (https://w3c.github.io/screen-orientation/,
    /// <c>screen.orientation</c>): <see cref="ScreenOrientationOptions.Provider"/> is the screen of the device, its orientation
    /// and its locks. The default is null: a desktop screen, whose orientation cannot be locked.
    /// </summary>
    public ScreenOrientationOptions? ScreenOrientation { get; init; }

    /// <summary>
    /// Gets or sets the host hooks of the VirtualKeyboard API (https://w3c.github.io/virtual-keyboard/,
    /// <c>navigator.virtualKeyboard</c>): <see cref="VirtualKeyboardOptions.Show"/> and <see cref="VirtualKeyboardOptions.Hide"/>
    /// show and hide the on-screen keyboard, whose geometry is reported by <see cref="VirtualKeyboardOptions.Provider"/>. The
    /// default is null: there is no virtual keyboard.
    /// </summary>
    public VirtualKeyboardOptions? VirtualKeyboard { get; init; }

    /// <summary>
    /// Gets or sets the host hooks of the viewport segments (https://drafts.csswg.org/css-viewport/#viewport-segments,
    /// <c>window.viewport.segments</c>, the <c>horizontal-viewport-segments</c> and <c>vertical-viewport-segments</c> media
    /// features and the <c>viewport-segment-*</c> environment variables): <see cref="ViewportSegmentsOptions.Provider"/>
    /// reports the display features (folds and hinges) that split the viewport. The default is null: the viewport has a single
    /// segment.
    /// </summary>
    public ViewportSegmentsOptions? ViewportSegments { get; init; }

    /// <summary>
    /// Gets or sets the host hooks of <c>navigator.scheduling.isInputPending()</c> (https://wicg.github.io/is-input-pending/):
    /// <see cref="PendingInputOptions.IsInputPending"/> tells whether input events are waiting to be dispatched to a window.
    /// The default is null: no input is pending (the input that the host gives to the library is dispatched at once).
    /// </summary>
    public PendingInputOptions? PendingInput { get; init; }

    /// <summary>
    /// Gets or sets the host hooks of the protocol handlers (https://html.spec.whatwg.org/multipage/system-state.html#custom-handlers,
    /// <c>navigator.registerProtocolHandler()</c>): <see cref="ProtocolHandlerOptions.Registry"/> holds the registered
    /// handlers, which handle the navigations to the URLs of their scheme. The default is null: the handlers are not
    /// registered, and the URLs whose scheme is not a fetch scheme are handed off to external software.
    /// </summary>
    public ProtocolHandlerOptions? ProtocolHandlers { get; init; }

    /// <summary>
    /// Gets or sets the webdriver-active flag (https://w3c.github.io/webdriver/#dfn-webdriver-active-flag), the value of
    /// <c>navigator.webdriver</c>: set it to tell the scripts that the pages are controlled by automation. The default is false.
    /// </summary>
    public bool IsWebDriverActive { get; init; }

    /// <summary>
    /// Gets or sets the HTTPS upgrades of the top-level navigations (https://github.com/whatwg/fetch/pull/1655): the
    /// <c>http:</c> URL of a navigation is fetched over <c>https:</c> first (and so are the <c>http:</c> URLs of its
    /// redirects), and over <c>http:</c> when the <c>https:</c> request fails or redirects back to the <c>http:</c> URL. The
    /// IP addresses, <c>localhost</c>, the hosts of a private network and the non-default ports are not upgraded (see
    /// <see cref="HttpsUpgradeOptions"/>). The default is null: the URLs are fetched as they are. The library loads the URLs
    /// that the application gives it, often from local or test servers, and an upgrade sends a request that the application
    /// did not ask for and changes the URL of the document; the feature is not part of the Fetch standard yet, and the browsers
    /// that implement it do not all enable it in every mode. Set it to <see cref="HttpsUpgradeOptions.Default"/> to browse
    /// the web as a browser that upgrades the navigations.
    /// </summary>
    public HttpsUpgradeOptions? HttpsUpgrades { get; init; }

    /// <summary>
    /// Gets or sets HTTP Strict Transport Security (HSTS, https://www.rfc-editor.org/rfc/rfc6797, https://fetch.spec.whatwg.org/#concept-main-fetch):
    /// the <c>http:</c> requests (the navigations, the subresources, the redirects and the <c>ws:</c> WebSockets) to a
    /// Known HSTS Host are sent to its <c>https:</c> URL, without fallback to <c>http:</c>. The hosts are the ones of the
    /// HSTS preload list of Chromium (<see cref="HstsOptions.UsePreloadList"/>), the ones learned from the
    /// <c>Strict-Transport-Security</c> header of the <c>https:</c> responses, and the ones of
    /// <see cref="HstsOptions.IsKnownHost"/>. The IP addresses and <c>localhost</c> are not upgraded. The default is
    /// <see cref="HstsOptions.Default"/>, as in the browsers; null disables HSTS.
    /// </summary>
    public HstsOptions? Hsts { get; init; } = HstsOptions.Default;

    /// <summary>The Known HSTS Hosts learned from the responses (see <see cref="Hsts"/>).</summary>
    internal HstsHostStore HstsHosts => Learned.HstsHosts;

    /// <summary>The hosts whose HTTPS upgrade failed recently (see <see cref="HttpsUpgrades"/>): their navigations are not upgraded.</summary>
    internal HttpsUpgradeAllowlist HttpsUpgradeAllowlist => Learned.HttpsUpgradeAllowlist;

    /// <summary>The list of notifications (https://notifications.spec.whatwg.org/#list-of-notifications) of the browsing contexts. Lock it to use it.</summary>
    internal List<NotificationRecord> ShownNotifications => Learned.ShownNotifications;

    /// <summary>
    /// The origins whose credentials cannot be returned without user mediation
    /// (https://w3c.github.io/webappsec-credential-management/#origin-requires-user-mediation), set by
    /// <c>navigator.credentials.preventSilentAccess()</c>. Lock it to use it.
    /// </summary>
    internal HashSet<string> OriginsRequiringUserMediation => Learned.OriginsRequiringUserMediation;

    /// <summary>The FedCM state of the user agent: the connected accounts set and the login status of the identity providers.</summary>
    internal IdentityCredentialState IdentityCredentials => Learned.IdentityCredentials;

    /// <summary>
    /// The state that the browsing contexts learn from the sites. A copy of the options (a <c>with</c> expression) copies the
    /// reference to the state of the original: the state is created again for the copy, so that it is not shared.
    /// </summary>
    private LearnedState Learned
    {
        get
        {
            while (true)
            {
                var state = Volatile.Read(ref _learnedState);
                if (state is not null && ReferenceEquals(state.Owner, this))
                    return state;

                var created = new LearnedState(this);
                if (Interlocked.CompareExchange(ref _learnedState, created, state) == state)
                    return created;
            }
        }
    }

    private sealed class LearnedState(BrowsingContextOptions owner)
    {
        public BrowsingContextOptions Owner { get; } = owner;

        public HstsHostStore HstsHosts { get; } = new();

        public HttpsUpgradeAllowlist HttpsUpgradeAllowlist { get; } = new();

        public List<NotificationRecord> ShownNotifications { get; } = [];

        public HashSet<string> OriginsRequiringUserMediation { get; } = new(StringComparer.Ordinal);

        public IdentityCredentialState IdentityCredentials { get; } = new();
    }
}

/// <summary>
/// Loads the documents of the navigations of the browsing contexts (e.g. the <c>src</c> of an <c>iframe</c>, or
/// <c>location.href = url</c>), the style sheets of the <c>@import</c> rules and, when a
/// <see cref="BrowsingContextOptions.ScriptEngine"/> is set, the external scripts and the HTTP requests of <c>fetch()</c> and
/// <c>XMLHttpRequest</c> (see <see cref="DocumentRequest.Destination"/>). The library never fetches anything by itself: the application provides
/// a loader, for instance the HTTP loader returned by <see cref="Create(HttpClient?)"/>, which decides which resources are available.
/// </summary>
/// <remarks>
/// The library uses the following headers of the responses (<see cref="DocumentResource.Headers"/>); the other headers
/// are ignored:
/// <list type="bullet">
/// <item><c>Accept-CH</c>, <c>Critical-CH</c> and <c>Clear-Site-Data</c>: the client hints that the origin of a top-level document opts into (see <see cref="BrowsingContextOptions.AcceptCHCache"/>).</item>
/// <item><c>Content-Type</c>: the MIME type and the encoding of the resource.</item>
/// <item><c>Content-Disposition</c>: a navigation to an <c>attachment</c> does not create a document.</item>
/// <item><c>Content-DPR</c>: the density of an image, which divides its natural size (as in Chromium).</item>
/// <item><c>Last-Modified</c>: <see cref="Document.LastModified"/>.</item>
/// <item><c>Content-Language</c>: the default language of the elements (e.g. <c>:lang()</c>): its first language.</item>
/// <item><c>Document-Policy</c>: <c>expect-no-linked-resources</c> disables the speculative parsing of the document (see <see cref="BrowsingContextOptions.SpeculativeParsing"/>).</item>
/// <item><c>Content-Security-Policy</c> and <c>Content-Security-Policy-Report-Only</c>: the fetch directives of the subresources, the <c>sandbox</c> directive and the Trusted Types directives (see <see cref="Document.TrustedTypesDirectives"/>), whose violations are reported (the <c>securitypolicyviolation</c> event and the <c>report-uri</c> reports).</item>
/// <item><c>Referrer-Policy</c>: the referrer policy of the document, which determines <see cref="DocumentRequest.Referrer"/> and <see cref="Document.Referrer"/>.</item>
/// <item><c>Refresh</c>: the declarative refresh of the document (see <see cref="BrowsingContextOptions.DeclarativeRefreshEnabled"/>).</item>
/// <item><c>X-Content-Type-Options</c>: <c>nosniff</c> blocks the scripts whose MIME type is not a JavaScript MIME type, and the style sheets whose MIME type is not <c>text/css</c>.</item>
/// </list>
/// <para>
/// The <c>file:</c> URLs are requested only for the local files: as in the browsers, a document whose URL is not a
/// <c>file:</c> URL (a document of the web, of a <c>data:</c> URL, a sandboxed document...) cannot navigate to a local file
/// nor load one as a subresource, unless it is an <c>about:blank</c> or <c>about:srcdoc</c> frame of the same origin as a
/// local file. The requests of <c>fetch()</c> and <c>XMLHttpRequest</c> never load a local file.
/// </para>
/// </remarks>
public abstract class DocumentLoader
{
    /// <summary>
    /// The maximum length of the body of a response of the loaders of <see cref="Create(HttpClient?)"/>, once decompressed
    /// (256 MiB): a longer body is a network error.
    /// </summary>
    public const long DefaultMaxResponseBodyLength = 256 * 1024 * 1024;

    /// <summary>
    /// Returns a loader that gets the documents with HTTP GET requests (only <c>http:</c> and <c>https:</c> URLs; the other
    /// URLs are network errors). It sends and stores the cookies of <see cref="DocumentRequest.CookieJar"/>, and
    /// follows the redirects itself (up to 20) when the client does not.
    /// </summary>
    /// <param name="httpClient">
    /// The client used to send the requests. Its handler should not use its own cookies (<c>UseCookies = false</c>) when
    /// <see cref="BrowsingContextOptions.CookieJar"/> is set. It should not follow the redirects (<c>AllowAutoRedirect = false</c>):
    /// the redirects the client follows are requested before the checks of the library, so that, for instance, an
    /// <c>http:</c> redirect to a host of <see cref="BrowsingContextOptions.Hsts"/> is sent over <c>http:</c> and its response is
    /// a network error. Its default request headers (<see cref="HttpClient.DefaultRequestHeaders"/>, such as an
    /// <c>Authorization</c> header) are sent with every request, to any URL, including the redirects to another origin: set
    /// them only when the documents request trusted URLs. When null, a shared loader is returned, whose client does not
    /// follow the redirects, does not use cookies, and decompresses the responses.
    /// </param>
    /// <remarks>
    /// <para>
    /// Any URL a document navigates to is requested (e.g. the <c>src</c> of its iframes). Do not use this loader with
    /// untrusted documents when the requests can reach private resources (server-side request forgery): use a client
    /// whose handler filters the destinations, or a custom <see cref="DocumentLoader"/>.
    /// </para>
    /// <para>
    /// A body longer than <see cref="DefaultMaxResponseBodyLength"/> once decompressed (see
    /// <see cref="Create(HttpClient?, long)"/>) is a network error, as is a body read at once (not as it arrives) whose
    /// data stops arriving for the <see cref="HttpClient.Timeout"/> of the client.
    /// </para>
    /// </remarks>
    [UnsupportedOSPlatform("browser")]
    public static DocumentLoader Create(HttpClient? httpClient = null) => httpClient is null ? HttpDocumentLoader.Shared : new HttpDocumentLoader(httpClient);

    /// <summary>
    /// Returns a loader that gets the documents with HTTP GET requests, as <see cref="Create(HttpClient?)"/>, whose responses
    /// have a body of <paramref name="maxResponseBodyLength"/> bytes at most.
    /// </summary>
    /// <param name="httpClient">The client used to send the requests (see <see cref="Create(HttpClient?)"/>).</param>
    /// <param name="maxResponseBodyLength">
    /// The maximum length of the body of a response, once decompressed: a longer body is a network error.
    /// </param>
    [UnsupportedOSPlatform("browser")]
    public static DocumentLoader Create(HttpClient? httpClient, long maxResponseBodyLength)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxResponseBodyLength);
        return new HttpDocumentLoader(httpClient ?? HttpDocumentLoader.Shared.HttpClient, maxResponseBodyLength);
    }

    /// <summary>
    /// Returns the address space of an IP address (https://wicg.github.io/local-network-access/#determine-the-ip-address-space):
    /// the value of <see cref="DocumentResource.AddressSpace"/> for a response sent by the server of this address.
    /// </summary>
    /// <param name="address">The IP address of the server.</param>
    public static IPAddressSpace GetAddressSpace(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return LocalNetworkAccess.GetAddressSpace(address);
    }

    /// <summary>
    /// Sends a request of the fetch algorithm of the library (https://fetch.spec.whatwg.org/#http-network-fetch): the document
    /// of a navigation, a subresource of a document (e.g. an external script, a style sheet, an image, see
    /// <see cref="DocumentRequest.Destination"/>), or a request of <c>fetch()</c> or <c>XMLHttpRequest</c>. The library
    /// follows the redirects (<see cref="DocumentRequest.FollowRedirects"/> is false: the loader returns the redirect
    /// responses) and checks each response (CORS, mixed content, content security policies...). Returns null when the
    /// resource is not available: the navigation then results in an error document with an opaque origin, as a network
    /// error (the <c>error</c> event is fired at a <c>script</c> or <c>style</c> element). An exception (including a
    /// cancellation) is also a network error.
    /// </summary>
    /// <remarks>
    /// The method is called from a task of the <see cref="DomEventLoop"/>. When it completes asynchronously, the document
    /// is created by a task queued on completion (from any thread): use <see cref="DomEventLoop.RunUntilIdleAsync"/> to
    /// wait for it. <paramref name="cancellationToken"/> is canceled when the navigation is aborted (e.g. another navigation
    /// of the browsing context starts, or the iframe is removed); the result of an aborted navigation is ignored.
    /// </remarks>
    public abstract ValueTask<DocumentResource?> LoadAsync(DocumentRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Opens the connection of a <see cref="WebSocket"/> (https://fetch.spec.whatwg.org/#concept-websocket-connection-obtain)
    /// and sends its opening handshake (https://websockets.spec.whatwg.org/#concept-websocket-establish): an HTTP/1.1 GET
    /// request to <see cref="DocumentRequest.Url"/> (an <c>http:</c> or <c>https:</c> URL, the URL of the WebSocket with
    /// the <c>http</c> or <c>https</c> scheme) whose <see cref="DocumentRequest.Mode"/> is <see cref="RequestMode.WebSocket"/>,
    /// with the headers of <see cref="DocumentRequest.Headers"/> (<c>Upgrade</c>, <c>Connection</c>, <c>Sec-WebSocket-Key</c>,
    /// <c>Sec-WebSocket-Version</c>, <c>Origin</c>...) and the headers of the connection (<c>Host</c>, <c>Cookie</c>...).
    /// Returns the response, or null when the connection cannot be established (a network error). The library validates
    /// the handshake: the response must have the <c>101</c> status, its headers, and the connection on which the frames are
    /// read and written (<see cref="DocumentResource.Connection"/>). The loader must not follow the redirects. The default
    /// implementation returns null: the WebSockets cannot connect.
    /// </summary>
    /// <remarks>
    /// The method is called from a task of the <see cref="DomEventLoop"/> of the global object of the WebSocket (a window or a
    /// worker). <paramref name="cancellationToken"/> is canceled when the WebSocket is closed (or its document is unloaded)
    /// before the connection is established. The library disposes the connection.
    /// </remarks>
    public virtual ValueTask<DocumentResource?> ConnectWebSocketAsync(DocumentRequest request, CancellationToken cancellationToken) => ValueTask.FromResult<DocumentResource?>(null);

    /// <summary>
    /// Establishes the session of a <c>WebTransport</c> object (https://w3c.github.io/webtransport/#initialize-webtransport-over-http):
    /// an extended CONNECT request (RFC 9220) to <see cref="WebTransportConnectionRequest.Url"/> over HTTP/3. Returns the
    /// session once the server accepted it, or null when it cannot be established (the server rejected it, the connection
    /// failed...): the scripts do not learn why. The library checks the content security policies and the mixed content
    /// before. The default implementation returns null: the WebTransport sessions cannot connect.
    /// </summary>
    /// <remarks>
    /// The method is called from a task of the <see cref="DomEventLoop"/> of the global object of the <c>WebTransport</c>
    /// object (a window or a worker). <paramref name="cancellationToken"/> is canceled when the session is closed (or its
    /// document is unloaded) before it is established. The library disposes the connection.
    /// </remarks>
    public virtual ValueTask<WebTransportConnection?> ConnectWebTransportAsync(WebTransportConnectionRequest request, CancellationToken cancellationToken) => ValueTask.FromResult<WebTransportConnection?>(null);
}

/// <summary>A request of a document, given to <see cref="DocumentLoader.LoadAsync"/>.</summary>
public sealed class DocumentRequest
{
    /// <summary>The exception thrown by the <see cref="DocumentLoader"/> when the request failed (the type of the <c>network-error</c> reports), or null.</summary>
    internal Exception? LoaderException { get; set; }

    /// <summary>Whether the request goes on when its page is closed (e.g. a keepalive request).</summary>
    internal bool OutlivesPage { get; init; }

    /// <summary>
    /// Gets the function that returns whether the body of a response is never used, given the status and the headers of the response
    /// (e.g. the CORS check blocks it), or null: the loader of the library does not wait for this body. It may be called from any thread.
    /// </summary>
    internal Func<int, IReadOnlyList<KeyValuePair<string, string>>, bool>? IsResponseBodyUnused { get; init; }

    /// <summary>Creates a request.</summary>
    /// <param name="url">The absolute URL of the document, serialized as specified by the WHATWG URL Standard.</param>
    public DocumentRequest(string url)
    {
        ArgumentNullException.ThrowIfNull(url);
        Url = url;
    }

    /// <summary>
    /// Gets the absolute URL of the document, serialized as specified by the WHATWG URL Standard. It keeps the fragment of the
    /// referenced URL (e.g. <c>https://example.com/icons.svg#home</c> for <c>&lt;use href="icons.svg#home"&gt;</c>), which an
    /// HTTP request does not send: remove it to look up a resource by URL.
    /// </summary>
    public string Url { get; }

    /// <summary>
    /// Gets the cookie store of the browsing context (<see cref="BrowsingContextOptions.CookieJar"/>), or null. Use
    /// <see cref="GetCookieHeader"/> and <see cref="StoreCookies"/> to send and store the cookies of the request.
    /// </summary>
    public CookieJar? CookieJar { get; init; }

    /// <summary>
    /// Gets the "site for cookies" of the document that initiated the request
    /// (https://httpwg.org/http-extensions/draft-ietf-httpbis-rfc6265bis.html#name-document-based-requests): the serialized
    /// top-level origin when the document and its ancestors are same-site with it, <c>null</c> (the string) when it is
    /// opaque (the request is cross-site), or null when the request has no client (e.g. <see cref="BrowsingContext.Navigate(string)"/>).
    /// It determines which SameSite cookies are sent and stored. The site for cookies of a top-level navigation
    /// (<see cref="RequestDestination.Document"/>) is its URL.
    /// </summary>
    public string? SiteForCookies { get; init; }

    /// <summary>
    /// Gets the serialized origin of the top-level document of the document that initiated the request, or null when the
    /// request has no client: its site is the partition key of the partitioned cookies (the <c>Partitioned</c> attribute).
    /// </summary>
    public string? TopLevelOrigin { get; init; }

    /// <summary>
    /// https://privacycg.github.io/storage-access/#request-eligible-for-storage-access: whether the request can use the
    /// storage access of its client (its unpartitioned cookies are then sent and stored when the <c>storage-access</c>
    /// permission is granted, see <see cref="StorageAccessPermissions"/>).
    /// </summary>
    internal StorageAccessEligibility StorageAccessEligibility { get; init; }

    /// <summary>The permission store of the <c>storage-access</c> permission of the client of the request, or null.</summary>
    internal PermissionStore? StorageAccessPermissions { get; init; }

    /// <summary>
    /// The destination of the navigation whose request is fetched again by a service worker (see <see cref="FetchRequest.NavigationDestination"/>),
    /// or null: it determines the context of the cookies instead of <see cref="Destination"/>.
    /// </summary>
    internal RequestDestination? NavigationDestination { get; init; }

    /// <summary>
    /// Gets the URLs of the redirects that led to this request, in order (the URL list of the request without its URL,
    /// https://fetch.spec.whatwg.org/#concept-request-url-list), when the request is created for a redirect: a request is
    /// cross-site when one of them is cross-site. The default is empty.
    /// </summary>
    public IReadOnlyList<string> RedirectUrls
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
        }
    } = [];

    /// <summary>
    /// Returns the value of the <c>Cookie</c> header of the request (the cookies of <see cref="CookieJar"/> for
    /// <see cref="Url"/>, https://httpwg.org/http-extensions/draft-ietf-httpbis-rfc6265bis.html#name-the-cookie-header-field),
    /// or null when no cookie is sent (e.g. <see cref="IncludeCredentials"/> is false). The value is an isomorphic string
    /// (each character is a byte).
    /// </summary>
    /// <param name="url">The URL of the request, or of a redirect followed by the loader (null for <see cref="Url"/>).</param>
    /// <param name="redirectUrls">The URLs of the redirects that led to <paramref name="url"/> (null for <see cref="RedirectUrls"/>).</param>
    public string? GetCookieHeader(string? url = null, IReadOnlyList<string>? redirectUrls = null)
    {
        var cookieHeader = IncludeCredentials && CookieJar is { } cookieJar && GetCookieContext(url, redirectUrls) is { } context ? cookieJar.GetCookieString(context) : null;
        if (url is null || url == Url)
        {
            _sentCookieHeader = cookieHeader;
            _hasSentCookieHeader = true;
        }

        return cookieHeader;
    }

    private string? _sentCookieHeader;
    private bool _hasSentCookieHeader;

    /// <summary>
    /// The <c>Cookie</c> header that the loader got for the URL of the request, or the current one when it did not ask for it.
    /// The cookies may have changed since (e.g. the <c>Set-Cookie</c> headers of the response).
    /// </summary>
    internal string? SentCookieHeader => _hasSentCookieHeader ? _sentCookieHeader : GetCookieHeader();

    /// <summary>
    /// Stores the cookies of the <c>Set-Cookie</c> headers of the response of the request in <see cref="CookieJar"/>
    /// (https://httpwg.org/http-extensions/draft-ietf-httpbis-rfc6265bis.html#name-the-set-cookie-header-field), unless
    /// <see cref="IncludeCredentials"/> is false.
    /// </summary>
    /// <param name="setCookieHeaders">The values of the <c>Set-Cookie</c> headers (isomorphic strings: each character is a byte).</param>
    /// <param name="url">The URL of the response: the URL of the request, or of a redirect followed by the loader (null for <see cref="Url"/>).</param>
    /// <param name="redirectUrls">The URLs of the redirects that led to <paramref name="url"/> (null for <see cref="RedirectUrls"/>).</param>
    public void StoreCookies(IEnumerable<string> setCookieHeaders, string? url = null, IReadOnlyList<string>? redirectUrls = null)
    {
        ArgumentNullException.ThrowIfNull(setCookieHeaders);
        if (!IncludeCredentials || CookieJar is not { } cookieJar || GetCookieContext(url, redirectUrls) is not { } context)
            return;

        foreach (var setCookie in setCookieHeaders)
        {
            cookieJar.ReceiveSetCookieString(context, setCookie);
        }
    }

    private CookieRequestContext? GetCookieContext(string? url, IReadOnlyList<string>? redirectUrls)
    {
        if (Urls.UrlParser.Parse(url ?? Url, baseUrl: null) is not { Scheme: "http" or "https" or "ws" or "wss" } parsed)
            return null;

        var previousUrls = new List<Urls.UrlRecord>();
        foreach (var redirectUrl in redirectUrls ?? RedirectUrls)
        {
            if (Urls.UrlParser.Parse(redirectUrl, baseUrl: null) is { } previous)
            {
                previousUrls.Add(previous);
            }
        }

        return CookieContexts.ForRequest(this, parsed, previousUrls);
    }

    /// <summary>
    /// Gets the destination of the request (https://fetch.spec.whatwg.org/#concept-request-destination): a document of a
    /// navigation, the script of a <c>script</c> element, or the style sheet of an <c>@import</c> rule. The default is
    /// <see cref="RequestDestination.Document"/>.
    /// </summary>
    public RequestDestination Destination { get; init; }

    /// <summary>
    /// Gets the element that initiated the request (e.g. the <c>script</c> element, or the <c>style</c> element of the style
    /// sheet that contains the <c>@import</c> rule), or null (e.g. a navigation).
    /// </summary>
    public Element? Initiator { get; init; }

    /// <summary>
    /// Gets the browsing context of the request: the browsing context that is navigated for a navigation request
    /// (<see cref="Mode"/> is <see cref="RequestMode.Navigate"/>), or the browsing context of the document that makes the
    /// request (its subresources, <c>fetch()</c>...). It is null for a request made by a worker, or by a document that has no
    /// browsing context. A loader can use it to attribute the requests to the frames of a page.
    /// </summary>
    public BrowsingContext? BrowsingContext { get; init; }

    /// <summary>
    /// Gets the serialized origin of the document that initiated the request (https://fetch.spec.whatwg.org/#concept-request-origin),
    /// e.g. <c>https://example.com</c>, or <c>null</c> (the string) when the origin is opaque. It is null when the request
    /// is not initiated by a document (e.g. <see cref="BrowsingContext.Navigate(string)"/>). A loader can use it to decide
    /// whether the resource is available to the initiator (e.g. to reject cross-origin requests).
    /// </summary>
    public string? Origin { get; init; }

    /// <summary>
    /// Gets the referrer of the request (https://fetch.spec.whatwg.org/#concept-request-referrer), as determined by
    /// <see cref="ReferrerPolicy"/>: the URL of the document that initiated the request, possibly reduced to its origin,
    /// or null for no referrer (e.g. <see cref="BrowsingContext.Navigate(string)"/>). A loader can send it as the
    /// <c>Referer</c> header.
    /// </summary>
    public string? Referrer { get; init; }

    /// <summary>
    /// Gets the referrer policy of the request (https://w3c.github.io/webappsec-referrer-policy/#referrer-policy), e.g.
    /// <c>strict-origin-when-cross-origin</c>: the <c>referrerpolicy</c> attribute of the initiator, the <c>Referrer-Policy</c>
    /// header or the <c>&lt;meta name="referrer"&gt;</c> of the document, or the default policy. A loader that follows the
    /// redirects should use it to determine the referrer of the next request.
    /// </summary>
    public string ReferrerPolicy { get; init; } = ReferrerPolicies.Default;

    /// <summary>Gets the mode of the request (https://fetch.spec.whatwg.org/#concept-request-mode). A loader can send the <c>Origin</c> header of the CORS requests.</summary>
    public RequestMode Mode { get; init; }

    /// <summary>
    /// Gets the integrity metadata of the request (https://fetch.spec.whatwg.org/#concept-request-integrity-metadata), e.g.
    /// the <c>integrity()</c> modifier of a CSS <c>url()</c>, or the empty string. The library checks that the body of the
    /// response matches it (https://w3c.github.io/webappsec-subresource-integrity/#does-response-match-metadatalist).
    /// </summary>
    public string Integrity
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
        }
    } = "";

    /// <summary>
    /// Gets whether the request is a speculative fetch of the HTML parser (see <see cref="BrowsingContextOptions.SpeculativeParsing"/>):
    /// the element that would fetch the resource is not parsed yet (<see cref="Initiator"/> is null), and the response is ignored.
    /// </summary>
    public bool IsSpeculative { get; init; }

    /// <summary>
    /// Gets whether the navigation is initiated with a user activation (https://fetch.spec.whatwg.org/#request-user-activation):
    /// the window of the initiator has transient activation. A loader can send the <c>Sec-Fetch-User</c> header
    /// (https://w3c.github.io/webappsec-fetch-metadata/#sec-fetch-user-header).
    /// </summary>
    public bool UserActivation { get; init; }

    /// <summary>Gets the method of the request (https://fetch.spec.whatwg.org/#concept-request-method): <c>GET</c>, or <c>POST</c> for the submission of a form with the POST method.</summary>
    public string Method { get; init; } = "GET";

    /// <summary>Gets the body of the request (https://fetch.spec.whatwg.org/#concept-request-body), e.g. the entry list of a submitted form, or null.</summary>
    public ReadOnlyMemory<byte>? Body { get; init; }

    /// <summary>Gets the <c>Content-Type</c> of the body of the request (e.g. <c>application/x-www-form-urlencoded</c>), or null when there is no body.</summary>
    public string? BodyContentType { get; init; }

    /// <summary>
    /// Gets the headers of the request, in their order (https://fetch.spec.whatwg.org/#concept-request-header-list): the
    /// headers set by the script (<c>fetch()</c> and <c>XMLHttpRequest</c>), and the <c>Accept</c>, <c>Content-Type</c>,
    /// <c>Content-Length</c>, <c>Origin</c>, <c>Referer</c>, Fetch Metadata (<c>Sec-Fetch-*</c>), client hints
    /// (<c>Sec-CH-*</c>, see <see cref="BrowsingContextOptions.ClientHints"/>), <c>Authorization</c> and
    /// cache headers added by the fetch algorithm of the library (and the <c>Ping-From</c> and <c>Ping-To</c> headers of the
    /// hyperlink auditing requests, <see cref="RequestDestination.Ping"/>). The loader adds the headers of the connection
    /// (e.g. <c>Host</c>, <c>Cookie</c>). It is empty for a request created by the application, whose headers the loader
    /// determines from the other properties (e.g. <see cref="Referrer"/> and <see cref="Destination"/>).
    /// </summary>
    public IReadOnlyList<KeyValuePair<string, string>> Headers
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
        }
    } = [];

    /// <summary>
    /// Gets whether the cookies of <see cref="CookieJar"/> are sent with the request, and the cookies of the response
    /// are stored (https://fetch.spec.whatwg.org/#http-network-or-cache-fetch, includeCredentials). It is false for a
    /// cross-origin request of <c>fetch()</c> or <c>XMLHttpRequest</c> without credentials. The default is true.
    /// </summary>
    public bool IncludeCredentials { get; init; } = true;

    /// <summary>
    /// Gets whether the loader should follow the redirects. When false, the loader returns the redirect responses (e.g. a
    /// <c>302</c> status with a <c>Location</c> header), and the library follows them as specified
    /// (https://fetch.spec.whatwg.org/#http-redirect-fetch, https://html.spec.whatwg.org/multipage/browsing-the-web.html#create-navigation-params-by-fetching):
    /// this is the case of all the requests of the library, whose redirect mode and checks (CORS, mixed content, content
    /// security policies...) apply to each response. A loader that follows the redirects anyway should set
    /// <see cref="DocumentResource.Url"/> and <see cref="DocumentResource.RedirectUrls"/>: the library checks these URLs
    /// once the response is received. The default is true (a request created by the application).
    /// </summary>
    public bool FollowRedirects { get; init; } = true;

    /// <summary>
    /// Gets whether the request is synchronous (a synchronous <c>XMLHttpRequest</c>): the event loop is blocked until the
    /// loader completes, so the loader must not wait for a task of the <see cref="DomEventLoop"/>.
    /// </summary>
    public bool IsSynchronous { get; init; }

    /// <summary>
    /// Gets whether the body of the response is read as it arrives (e.g. the response of <c>fetch()</c>, whose body is a
    /// <c>ReadableStream</c>, or the resource of a media element): the loader should return the response once its headers
    /// are received, with the rest of its body in <see cref="DocumentResource.RemainingContentBytes"/>. A loader that returns
    /// the complete body is still supported.
    /// </summary>
    public bool StreamsResponseBody { get; init; }

    /// <summary>
    /// Gets the callback that <see cref="ReportInterimResponse"/> calls with the status and the headers of each interim
    /// response, or null. The library sets it on the requests it sends. A loader that sends a request to another loader with
    /// a new <see cref="DocumentRequest"/> forwards the interim responses with <c>InterimResponseHandler = request.ReportInterimResponse</c>.
    /// </summary>
    public Action<int, IReadOnlyList<KeyValuePair<string, string>>>? InterimResponseHandler { get; init; }

    /// <summary>
    /// Reports an interim response (https://fetch.spec.whatwg.org/#concept-response-status, an informational <c>1xx</c> status
    /// other than <c>101</c>) received before the final response, e.g. a <c>100 Continue</c> or a <c>103 Early Hints</c>
    /// response. The loader calls it, from any thread, before it returns the final response of the request. The time of the
    /// first interim response is the <c>firstInterimResponseStart</c> of the resource timing entry, and the <c>Link</c>
    /// headers of the first <c>103</c> response of the navigation of a top-level browsing context preload their resources
    /// (https://html.spec.whatwg.org/multipage/semantics.html#early-hints), which the new document uses. An interim response
    /// whose header is not valid makes the request a network error. A loader that does not report the interim responses is
    /// still supported (<see cref="HttpClient"/> does not expose them).
    /// </summary>
    /// <param name="statusCode">The status of the interim response, between 100 and 199 (except 101).</param>
    /// <param name="headers">The headers of the interim response, as byte strings.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="statusCode"/> is not the status of an interim response.</exception>
    public void ReportInterimResponse(int statusCode, IReadOnlyList<KeyValuePair<string, string>> headers)
    {
        if (statusCode is < 100 or > 199 or 101)
            throw new ArgumentOutOfRangeException(nameof(statusCode), statusCode, "The status of an interim response is between 100 and 199, except 101.");

        ArgumentNullException.ThrowIfNull(headers);
        InterimResponseHandler?.Invoke(statusCode, headers);
    }
}

/// <summary>The destination of a <see cref="DocumentRequest"/> (https://fetch.spec.whatwg.org/#concept-request-destination).</summary>
public enum RequestDestination
{
    /// <summary>
    /// The document of the navigation of a top-level browsing context (e.g. <see cref="BrowsingContext.Navigate(string)"/>,
    /// <c>window.open()</c>). The navigations of the nested browsing contexts are <see cref="Iframe"/>, <see cref="Frame"/>,
    /// <see cref="Embed"/> and <see cref="Object"/>.
    /// </summary>
    Document,

    /// <summary>The classic script of a <c>script</c> element.</summary>
    Script,

    /// <summary>A style sheet: the one of a <c>&lt;link rel="stylesheet"&gt;</c> or of an <c>@import</c> rule (https://drafts.csswg.org/css-cascade-5/#fetch-an-import).</summary>
    Style,

    /// <summary>
    /// An image: the one of an <c>img</c> element (https://html.spec.whatwg.org/multipage/images.html#update-the-image-data),
    /// of an SVG <c>image</c> element or the poster of a <c>video</c> element. The resource should be returned as bytes.
    /// </summary>
    Image,

    /// <summary>
    /// A font: the font file of a font face (https://drafts.csswg.org/css-font-loading/#font-face-load) or the resource of a
    /// <c>&lt;link rel="preload" as="font"&gt;</c>. The resource should be returned as bytes.
    /// </summary>
    Font,

    /// <summary>The JSON module of an <c>import</c> with <c>{ type: "json" }</c> (https://html.spec.whatwg.org/multipage/webappapis.html#fetch-a-single-module-script).</summary>
    Json,

    /// <summary>The text module of an <c>import</c> with <c>{ type: "text" }</c> (https://html.spec.whatwg.org/multipage/webappapis.html#fetch-destination-from-module-type).</summary>
    Text,

    /// <summary>
    /// The empty destination: a request of <c>fetch()</c> or of <c>XMLHttpRequest</c>. The resource should be returned as
    /// bytes, with its status and its headers.
    /// </summary>
    Empty,

    /// <summary>
    /// A hyperlink auditing ping (https://html.spec.whatwg.org/multipage/links.html#hyperlink-auditing): a POST request
    /// whose body is <c>PING</c>, sent to the URLs of the <c>ping</c> attribute of a followed hyperlink. The response is ignored.
    /// </summary>
    Ping,

    /// <summary>The document of the navigation of an <c>iframe</c> element (e.g. its <c>src</c>).</summary>
    Iframe,

    /// <summary>The document of the navigation of a <c>frame</c> element.</summary>
    Frame,

    /// <summary>The document of the navigation of an <c>embed</c> element.</summary>
    Embed,

    /// <summary>The document of the navigation of an <c>object</c> element.</summary>
#pragma warning disable CA1720 // The name of the destination of the specification
    Object,
#pragma warning restore CA1720

    /// <summary>The script of a dedicated worker.</summary>
    Worker,

    /// <summary>The script of a shared worker.</summary>
    SharedWorker,

    /// <summary>The script of a service worker (https://w3c.github.io/ServiceWorker/#update-algorithm), and the scripts it imports.</summary>
    ServiceWorker,

    /// <summary>
    /// A violation report of a content security policy (https://w3c.github.io/webappsec-csp/#report-violation): a POST
    /// request whose body is the JSON report (<c>application/csp-report</c>), sent to the URLs of the <c>report-uri</c>
    /// directive. The response is ignored.
    /// </summary>
    Report,

    /// <summary>
    /// The media resource of an <c>audio</c> element (https://html.spec.whatwg.org/multipage/media.html#concept-media-load-resource),
    /// fetched when a <see cref="BrowsingContextOptions.MediaBackend"/> is set. The resource should be returned as bytes.
    /// </summary>
    Audio,

    /// <summary>
    /// The media resource of a <c>video</c> element (https://html.spec.whatwg.org/multipage/media.html#concept-media-load-resource),
    /// fetched when a <see cref="BrowsingContextOptions.MediaBackend"/> is set. The resource should be returned as bytes.
    /// </summary>
    Video,

    /// <summary>
    /// The resource of a <c>track</c> element (https://html.spec.whatwg.org/multipage/media.html#start-the-track-processing-model)
    /// or of a <c>&lt;link rel=preload as=track&gt;</c> element: a WebVTT file. The resource should be returned as bytes.
    /// </summary>
    Track,

    /// <summary>
    /// A module script of a paint worklet (<c>CSS.paintWorklet.addModule()</c>, https://html.spec.whatwg.org/multipage/worklets.html#fetch-a-worklet-script-graph),
    /// and the modules it imports.
    /// </summary>
    PaintWorklet,

    /// <summary>
    /// A speculation rule set of the <c>Speculation-Rules</c> header of a document
    /// (https://html.spec.whatwg.org/multipage/speculative-loading.html#the-speculation-rules-header).
    /// </summary>
    SpeculationRules,

    /// <summary>
    /// A module script of an audio worklet (<c>audioContext.audioWorklet.addModule()</c>,
    /// https://webaudio.github.io/web-audio-api/#AudioWorklet), and the modules it imports.
    /// </summary>
    AudioWorklet,

    /// <summary>
    /// An XSLT stylesheet: the one of an <c>&lt;?xml-stylesheet type="text/xsl"?&gt;</c> processing instruction of an XML
    /// document, or of an <c>xsl:include</c> or <c>xsl:import</c> element (see <see cref="XsltProcessor"/>).
    /// </summary>
    Xslt,

    /// <summary>
    /// A request of Federated Credential Management to an identity provider (https://w3c-fedid.github.io/FedCM/#idp-api): its
    /// well-known file, its config file, its accounts, client metadata, identity assertion and disconnect endpoints, and the
    /// pictures of its accounts. The resource should be returned as bytes, with its status and its headers.
    /// </summary>
    WebIdentity,
}

/// <summary>The mode of a <see cref="DocumentRequest"/> (https://fetch.spec.whatwg.org/#concept-request-mode).</summary>
public enum RequestMode
{
    /// <summary>A request whose response can come from any origin without CORS (e.g. a classic script, an image).</summary>
    NoCors,

    /// <summary>
    /// A CORS request (e.g. a module script, a script with a <c>crossorigin</c> attribute): a response from another origin
    /// must allow the origin of the request with its <c>Access-Control-Allow-Origin</c> header
    /// (https://fetch.spec.whatwg.org/#cors-check), else it is a network error. The library performs the check.
    /// </summary>
    Cors,

    /// <summary>The request of a navigation.</summary>
    Navigate,

    /// <summary>A request whose response must come from the same origin (e.g. <c>fetch(url, { mode: "same-origin" })</c>).</summary>
    SameOrigin,

    /// <summary>The opening handshake of a <see cref="WebSocket"/> (see <see cref="DocumentLoader.ConnectWebSocketAsync"/>).</summary>
    WebSocket,
}

/// <summary>
/// A resource returned by <see cref="DocumentLoader.LoadAsync"/>: the response of a request, with the decoded text or the
/// bytes of its body, its status and its headers.
/// </summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../../../tests/Meziantou.Framework.WebPlatform.Tests/Dom/ResponseHeadersTests.cs" ref:region="DocumentResource_Example" ref:dedent="true">
/// // A resource created from its decoded content
/// var page = new DocumentResource("&lt;p&gt;Hello&lt;/p&gt;");
/// Assert.Equal("&lt;p&gt;Hello&lt;/p&gt;", page.Content);
///
/// // A resource created from its bytes, decoded using the charset of the Content-Type header
/// var bytes = "console.log('Hello');"u8.ToArray();
/// var script = new DocumentResource(bytes) { Headers = [new("Content-Type", "text/javascript; charset=utf-8")] };
/// Assert.Null(script.Content);
/// Assert.Equal(bytes, script.ContentBytes?.ToArray());
/// </code>
/// </example>
public sealed class DocumentResource
{
    /// <summary>Creates a resource from its decoded content.</summary>
    /// <param name="content">The decoded content of the resource.</param>
    public DocumentResource(string content)
    {
        ArgumentNullException.ThrowIfNull(content);
        Content = content;
    }

    /// <summary>
    /// Creates a resource from its bytes. The encoding is determined as specified: the byte order mark, the <c>charset</c>
    /// parameter of the <c>Content-Type</c> header, then the <c>&lt;meta charset&gt;</c> of an HTML document (or UTF-8 for
    /// the other documents, and the encoding of the document for the scripts and style sheets).
    /// </summary>
    /// <param name="content">
    /// The bytes of the resource. They must not be modified once the resource is returned by the loader: the library keeps
    /// them without a copy (e.g. the HTTP cache stores them, and the documents, scripts and images read them later), so a
    /// loader must not return a buffer that it reuses or returns to a pool.
    /// </param>
    public DocumentResource(ReadOnlyMemory<byte> content)
    {
        ContentBytes = content;
    }

    /// <summary>Gets the decoded content of the resource, or null when it was created from bytes.</summary>
    public string? Content { get; }

    /// <summary>Gets the bytes of the resource, or null when it was created from its decoded content.</summary>
    public ReadOnlyMemory<byte>? ContentBytes { get; }

    /// <summary>
    /// Gets or sets the rest of the body of a response that arrives over time (e.g. a chunked response), after the bytes of
    /// <see cref="ContentBytes"/>, or null when the body is complete. The HTML document of a navigation is parsed as its
    /// chunks arrive: the parser waits for the next chunk at the end of the bytes received so far (and, when the response
    /// does not declare the encoding, for the bytes that determine it), and the document is complete at the end of the
    /// sequence. The events of an <see cref="EventSource"/> are dispatched as the chunks of its event stream arrive (the
    /// sequence is enumerated with the cancellation token of the request, which is canceled when the event source is
    /// closed). The other requests, and the navigations to a document that is not an HTML document, wait for the end of
    /// the sequence and get the complete body; an HTML document created from its decoded content ignores the sequence. The
    /// enumerator is disposed when the body is not needed (e.g. a navigation whose response does not create a document). The
    /// body of a response that is not used (e.g. a response blocked by the CORS check) may never be enumerated: an enumerator is
    /// created and disposed, and the cancellation token given to <see cref="DocumentLoader.LoadAsync"/> is canceled, so that
    /// the loader can close its connection.
    /// </summary>
    public IAsyncEnumerable<ReadOnlyMemory<byte>>? RemainingContentBytes { get; init; }

    /// <summary>The same response, with another sequence for the rest of its body.</summary>
    internal DocumentResource WithRemainingContentBytes(IAsyncEnumerable<ReadOnlyMemory<byte>> remainingContentBytes)
        => new(this) { RemainingContentBytes = remainingContentBytes };

    /// <summary>Returns the resource without its body.</summary>
    internal DocumentResource WithoutBody() => new(this, hasBody: false);

    private DocumentResource(DocumentResource resource, bool hasBody = true)
    {
        Content = hasBody ? resource.Content : null;
        ContentBytes = hasBody ? resource.ContentBytes : ReadOnlyMemory<byte>.Empty;
        StatusCode = resource.StatusCode;
        StatusText = resource.StatusText;
        Headers = resource.Headers;
        Url = resource.Url;
        HasRewrittenUrl = resource.HasRewrittenUrl;
        RedirectUrls = resource.RedirectUrls;
        AddressSpace = resource.AddressSpace;
        ResponseType = resource.ResponseType;
        Connection = resource.Connection;
    }

    /// <summary>
    /// Gets or sets the HTTP status code of the response (https://fetch.spec.whatwg.org/#concept-response-status). The
    /// default is 200. The body of a document is displayed whatever its status (e.g. a 404 page), except for the 204 and 205
    /// statuses, which do not create a document. A script or an imported style sheet whose status is not in the range
    /// 200-299 is a network error.
    /// </summary>
    public int StatusCode { get; init; } = 200;

    /// <summary>
    /// Gets or sets the status message of the response (https://fetch.spec.whatwg.org/#concept-response-status-message),
    /// e.g. <c>OK</c> (the <c>statusText</c> of <c>fetch()</c> and <c>XMLHttpRequest</c>). The default is null: the
    /// reason phrase of <see cref="StatusCode"/>.
    /// </summary>
    public string? StatusText { get; init; }

    /// <summary>
    /// Gets or sets the headers of the response, in their order (https://fetch.spec.whatwg.org/#concept-response-header-list).
    /// The names are compared ASCII case-insensitively, and the values of headers with the same name are combined as
    /// specified. The default is no header.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The <c>Content-Type</c> header is the MIME type of the resource, possibly with parameters (e.g.
    /// <c>text/html; charset=utf-8</c>). The document of a navigation is created from <c>text/html</c> (the default when
    /// there is no valid <c>Content-Type</c>), an XML MIME type (e.g. <c>application/xhtml+xml</c> or <c>image/svg+xml</c>)
    /// or <c>text/plain</c>; the other types create a document without content.
    /// </para>
    /// <para>The other headers used by the library are listed in the documentation of <see cref="DocumentLoader"/>.</para>
    /// </remarks>
    public IReadOnlyList<KeyValuePair<string, string>> Headers
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
        }
    } = [];

    /// <summary>Gets or sets the URL of the response (e.g. after redirects). The default is the requested URL.</summary>
    public string? Url { get; init; }

    /// <summary>Whether the fetch gave the response the URL of the request because it had none (e.g. a response created by a service worker).</summary>
    internal bool HasRewrittenUrl { get; init; }

    /// <summary>
    /// Gets or sets the URLs of the redirects between the requested URL and <see cref="Url"/>, in order (the URL list of the
    /// response without its first and last URLs, https://fetch.spec.whatwg.org/#concept-response-url-list). A redirect to
    /// another origin taints the response of a no-CORS request, e.g. the rules of a style sheet cannot be accessed. The
    /// default is no redirect.
    /// </summary>
    public IReadOnlyList<string> RedirectUrls
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
        }
    } = [];

    /// <summary>
    /// Gets or sets the connection of the response to the opening handshake of a WebSocket, whose status is <c>101</c>
    /// (Switching Protocols): the stream on which the frames of the WebSocket protocol are read and written
    /// (https://www.rfc-editor.org/rfc/rfc6455#section-5), positioned after the headers of the response. See
    /// <see cref="DocumentLoader.ConnectWebSocketAsync"/>. The library disposes it. The default is null.
    /// </summary>
    public Stream? Connection { get; init; }

    /// <summary>
    /// Gets or sets the address space of the server that sent the response (see <see cref="DocumentLoader.GetAddressSpace"/>),
    /// for Local Network Access (https://wicg.github.io/local-network-access/): the documents and the workers loaded from a
    /// <see cref="IPAddressSpace.Public"/> address need the <c>local-network</c> or the <c>loopback-network</c> permission to
    /// use the responses that come from the other address spaces. The default is null: the address is not known, and only the
    /// URLs whose host is an IP address or <c>localhost</c> tell it.
    /// </summary>
    public IPAddressSpace? AddressSpace { get; set; }

    /// <summary>
    /// The type of the response of the fetch algorithm whose internal response is this resource (https://fetch.spec.whatwg.org/#concept-response-type):
    /// <see cref="FetchResponseType.Basic"/> or <see cref="FetchResponseType.Cors"/> for a CORS-same-origin response,
    /// <see cref="FetchResponseType.Opaque"/> for a cross-origin response of a no-cors request (see <see cref="FetchResponse.ToDocumentResource"/>).
    /// </summary>
    internal FetchResponseType ResponseType { get; init; }

    /// <summary>
    /// Whether the response is CORS-same-origin (https://html.spec.whatwg.org/multipage/urls-and-fetching.html#cors-same-origin):
    /// its type is "basic", "cors" or "default" (a response created by a service worker).
    /// </summary>
    internal bool IsCorsSameOrigin => ResponseType is FetchResponseType.Basic or FetchResponseType.Cors or FetchResponseType.Default;

    /// <summary>The MIME type of the Content-Type header (https://fetch.spec.whatwg.org/#concept-header-extract-mime-type), or null.</summary>
    internal Infra.MimeType? MimeType
    {
        get
        {
            if (!_mimeTypeExtracted)
            {
                _mimeType = HeaderList.ExtractMimeType(Headers);
                _mimeTypeExtracted = true;
            }

            return _mimeType;
        }
    }

    private Infra.MimeType? _mimeType;
    private bool _mimeTypeExtracted;

    /// <summary>
    /// Whether the computed MIME type of the response in a style context is <c>text/css</c>
    /// (https://mimesniff.spec.whatwg.org/#sniffing-in-a-style-context): the Content-Type is <c>text/css</c>, or it is missing
    /// or not a valid MIME type (the supplied MIME type is undefined), as in the browsers. A response with the
    /// <c>X-Content-Type-Options: nosniff</c> header and no valid <c>text/css</c> Content-Type is blocked (<see cref="IsBlocked(RequestDestination)"/>).
    /// </summary>
    internal bool IsCssInStyleContext => MimeType is not { } mimeType || mimeType.Essence == "text/css";

    /// <summary>Returns whether the status is an ok status (https://fetch.spec.whatwg.org/#ok-status).</summary>
    internal bool IsOkStatus => HeaderList.IsOkStatus(StatusCode);

    /// <summary>
    /// Returns whether the response is blocked, and is then a network error (https://fetch.spec.whatwg.org/#main-fetch):
    /// https://fetch.spec.whatwg.org/#should-response-to-request-be-blocked-due-to-mime-type? and
    /// https://fetch.spec.whatwg.org/#should-response-to-request-be-blocked-due-to-nosniff?.
    /// </summary>
    internal bool IsBlocked(RequestDestination destination) => IsBlocked(Headers, destination);

    /// <inheritdoc cref="IsBlocked(RequestDestination)"/>
    internal static bool IsBlocked(IReadOnlyList<KeyValuePair<string, string>> headers, RequestDestination destination)
    {
        if (destination is RequestDestination.PaintWorklet or RequestDestination.AudioWorklet)
        {
            destination = RequestDestination.Script;
        }

        if (destination is not (RequestDestination.Script or RequestDestination.Style))
            return false;

        var mimeType = HeaderList.ExtractMimeType(headers);
        if (destination == RequestDestination.Script && mimeType is not null &&
            (mimeType.Type is "audio" or "image" or "video" || mimeType.Essence == "text/csv"))
        {
            return true;
        }

        if (!HeaderList.DetermineNosniff(headers))
            return false;

        return destination switch
        {
            RequestDestination.Script => mimeType is not { IsJavaScript: true },
            RequestDestination.Style => mimeType?.Essence != "text/css",
            _ => false,
        };
    }

    /// <summary>
    /// Whether the quirks mode MIME type quirk applies to the style sheet of a request of <paramref name="requestUrl"/>
    /// (https://html.spec.whatwg.org/multipage/links.html#link-type-stylesheet): the document is in quirks mode and has the same
    /// origin as the URL of the response (after the redirects). The origin of a <c>data:</c> URL is opaque. As in the
    /// browsers, the response must also be CORS-same-origin (a no-CORS request redirected through another origin is not).
    /// </summary>
    internal bool IsStyleSheetQuirkApplicable(Urls.UrlRecord requestUrl, Document document)
    {
        if (document.Mode != DocumentMode.Quirks)
            return false;

        var responseUrl = Url is { } url ? Urls.UrlParser.Parse(url, baseUrl: null) : requestUrl;
        return responseUrl is not null && responseUrl.Scheme != "data" && responseUrl.SerializeOrigin() is var origin && origin != "null" && origin == document.SerializeOrigin();
    }

    /// <summary>Creates a resource whose Content-Type header is <paramref name="contentType"/>.</summary>
    internal static DocumentResource Create(string content, string contentType) => new(content) { Headers = [new("Content-Type", contentType)] };

    /// <summary>Creates a resource whose Content-Type header is <paramref name="contentType"/>.</summary>
    internal static DocumentResource Create(ReadOnlyMemory<byte> content, string contentType) => new(content) { Headers = [new("Content-Type", contentType)] };
}

/// <summary>
/// The preferences of the user for the speculative loads of the speculation rules (see <see cref="BrowsingContextOptions.SpeculativeLoading"/>),
/// e.g. a data saver mode. The specification lets the user agent decline any speculative load.
/// </summary>
public sealed record SpeculativeLoadingOptions
{
    /// <summary>Gets the default preferences: the documents are prefetched and prerendered, without hiding the IP address of the client.</summary>
    public static SpeculativeLoadingOptions Default { get; } = new();

    /// <summary>
    /// Gets or sets whether the candidates of the speculation rules are prefetched (https://wicg.github.io/nav-speculation/prefetch.html).
    /// When it is false, nothing is prefetched nor prerendered. The default is true.
    /// </summary>
    public bool PrefetchEnabled { get; init; } = true;

    /// <summary>
    /// Gets or sets whether the <c>prerender</c> candidates of the speculation rules are prerendered
    /// (https://wicg.github.io/nav-speculation/prerendering.html). When it is false, they are prefetched. The default is true.
    /// </summary>
    public bool PrerenderEnabled { get; init; } = true;

    /// <summary>
    /// Gets or sets whether the <see cref="DocumentLoader"/> hides the IP address of the client (e.g. with a proxy) for the
    /// requests whose <c>Sec-Purpose</c> header is <c>prefetch;anonymous-client-ip</c>. When it is false (the default), the
    /// cross-origin candidates of the rules that require it (<c>"requires": ["anonymous-client-ip-when-cross-origin"]</c>)
    /// are not prefetched, and their prefetches are canceled when they are redirected to another origin.
    /// </summary>
    public bool AnonymousClientIpSupported { get; init; }
}
