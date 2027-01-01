using System.Net;
using System.Text;
using Meziantou.Framework.WebPlatform.Dom.FileApi;
using Meziantou.Framework.WebPlatform.Encodings;
using Meziantou.Framework.WebPlatform.Html;
using Meziantou.Framework.WebPlatform.Infra;
using Meziantou.Framework.WebPlatform.Urls;
using Meziantou.Framework.WebPlatform.Xml;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>The window type of the rules for choosing a navigable (https://html.spec.whatwg.org/multipage/document-sequences.html#the-rules-for-choosing-a-navigable).</summary>
internal enum WindowType
{
    ExistingOrNone,
    NewAndUnrestricted,
    NewWithNoOpener,
}

/// <summary>https://html.spec.whatwg.org/multipage/browsing-the-web.html#navigationhistorybehavior</summary>
/// <seealso href="https://html.spec.whatwg.org/multipage/nav-history-apis.html#navigationhistorybehavior"/>
[IdlInterface("NavigationHistoryBehavior", "https://html.spec.whatwg.org/multipage/nav-history-apis.html#navigationhistorybehavior")]
public enum NavigationHistoryBehavior
{
    /// <summary>
    /// Lets the user agent choose: a new entry is pushed, unless the navigation targets the current URL, in which case
    /// the current entry is replaced.
    /// </summary>
    /// <seealso href="https://html.spec.whatwg.org/multipage/nav-history-apis.html#dom-navigationhistorybehavior-auto"/>
    [IdlMember("auto", "https://html.spec.whatwg.org/multipage/nav-history-apis.html#dom-navigationhistorybehavior-auto")]
    Auto,

    /// <summary>Adds a new entry to the session history.</summary>
    /// <seealso href="https://html.spec.whatwg.org/multipage/nav-history-apis.html#dom-navigationhistorybehavior-push"/>
    [IdlMember("push", "https://html.spec.whatwg.org/multipage/nav-history-apis.html#dom-navigationhistorybehavior-push")]
    Push,

    /// <summary>Replaces the current entry of the session history.</summary>
    /// <seealso href="https://html.spec.whatwg.org/multipage/nav-history-apis.html#dom-navigationhistorybehavior-replace"/>
    [IdlMember("replace", "https://html.spec.whatwg.org/multipage/nav-history-apis.html#dom-navigationhistorybehavior-replace")]
    Replace,
}

/// <summary>
/// A navigable and its active browsing context (https://html.spec.whatwg.org/multipage/document-sequences.html#navigables).
/// A <see cref="BrowsingContext"/> created by the application is a top-level traversable; the <c>iframe</c> and
/// <c>frame</c> elements of its documents create nested browsing contexts.
/// </summary>
/// <remarks>
/// <para>
/// Documents are loaded in a browsing context by navigating it: <see cref="Navigate(string, Func{Url, string})"/> and
/// <see cref="Navigate(string, Func{Url, DocumentResource})"/> load content provided by the application, and
/// <see cref="Navigate(string)"/> loads the document provided by <see cref="BrowsingContextOptions.DocumentLoader"/>. The
/// loaded document becomes the active document of the browsing context: it has a <see cref="Document.DefaultView"/>, and
/// the load events are fired by the tasks of the <see cref="DomEventLoop"/>.
/// </para>
/// <para>
/// Nothing is fetched: the documents of the navigations to other URLs than <c>about:blank</c> and <c>about:srcdoc</c> are
/// provided by <see cref="BrowsingContextOptions.DocumentLoader"/>. No script is executed unless
/// <see cref="BrowsingContextOptions.ScriptEngine"/> is set.
/// </para>
/// <para>
/// A top-level browsing context is the root of a browsing context group, which has its own <see cref="DomEventLoop"/>.
/// <see cref="Dispose"/> discards its documents and the pending tasks of its event loop.
/// </para>
/// </remarks>
public sealed partial class BrowsingContext : IDisposable
{
    private const string AboutBlank = "about:blank";

    /// <summary>
    /// The maximum number of ancestors of a navigable that navigates, and of the parent of a new child navigable (Firefox
    /// allows 10 nested frames).
    /// </summary>
    private const int MaxNestingDepth = 20;

    /// <summary>
    /// The maximum number of descendant navigables of a top-level traversable (Chrome allows 1000 frames in a page,
    /// <c>Page::kMaxNumberOfFrames</c>).
    /// </summary>
    internal const int MaxDescendantNavigables = 1000;
    private static readonly UrlRecord AboutSrcdocUrl = UrlParser.Parse("about:srcdoc", baseUrl: null)!;
    private static int s_nextNavigationId;

    private int _ongoingNavigation;

    /// <summary>
    /// The identifier of the ongoing navigation, or 0. The identifiers increase: a navigation whose identifier is greater
    /// than a given value started after it.
    /// </summary>
    internal int OngoingNavigationId => _ongoingNavigation;

    /// <summary>
    /// Gets whether a navigation of the browsing context is ongoing: it started (e.g. <c>location.href</c> was set, or a link
    /// was followed), and its document is not active yet. It becomes false when the new document is active, and when the
    /// navigation ends without a new document (e.g. a 204 response, or a navigation canceled by another one).
    /// </summary>
    public bool IsNavigating => _ongoingNavigation != 0;

    /// <summary>The identifier that the next navigation will exceed (see <see cref="OngoingNavigationId"/>).</summary>
    internal static int LastNavigationId => Volatile.Read(ref s_nextNavigationId);
#pragma warning disable CA2213 // The cancellation of an aborted navigation is not disposed, as the loader may still use its token
    private CancellationTokenSource? _loaderCancellation;

    // The source is canceled when the browsing context is destroyed: it has nothing else to release
    private readonly CancellationTokenSource _disposal = new();
#pragma warning restore CA2213

    /// <summary>Canceled when this top-level browsing context is destroyed (see <see cref="Top"/> for a nested one).</summary>
    internal CancellationToken DisposalToken => _disposal.Token;

    private DocumentParameters? _pendingDocumentParameters;
    private BlobUrlStore? _blobUrls;
    private List<BroadcastChannel>? _broadcastChannels;
    private StorageShed? _localStorageShed;
    private IndexedDBBackend? _indexedDBBackend;
    private CacheStorageBackend? _cacheStorageBackend;
    private FileSystemBackend? _fileSystemBackend;
    private MediaKeysStorageBackend? _mediaKeysStorageBackend;
    private StoragePersistenceState? _storagePersistence;
    private StorageShed? _sessionStorageShed;
    private ServiceWorkerBackend? _serviceWorkerBackend;

    /// <summary>Creates a top-level browsing context, whose active document is an initial <c>about:blank</c> document.</summary>
    public BrowsingContext(BrowsingContextOptions? options = null)
        : this(options ?? new BrowsingContextOptions(), parent: null, container: null, groupOwner: null, creator: null, name: "")
    {
    }

    /// <summary>https://html.spec.whatwg.org/multipage/document-sequences.html#creating-a-new-browsing-context</summary>
    /// <param name="options">The options.</param>
    /// <param name="parent">The parent of a nested browsing context.</param>
    /// <param name="container">The container of a nested browsing context.</param>
    /// <param name="groupOwner">The browsing context created by the application that owns the group of an auxiliary browsing context.</param>
    /// <param name="creator">The document that creates an auxiliary browsing context (its opener), or null.</param>
    /// <param name="name">The target name of an auxiliary browsing context.</param>
    /// <param name="popupSandboxingFlags">The popup sandboxing flag set of an auxiliary browsing context.</param>
    private BrowsingContext(BrowsingContextOptions options, BrowsingContext? parent, Element? container, BrowsingContext? groupOwner, Document? creator, string name, SandboxingFlags popupSandboxingFlags = SandboxingFlags.None, bool prerendering = false)
    {
        if (options.RenderingBackend is not null)
        {
            Css.Cascade.StyleEngine.StartPreparation(options.ScriptingEnabled);
        }

        IsPrerendering = prerendering;
        _hasSystemFocus = !prerendering;
        _popupSandboxingFlags = popupSandboxingFlags;
        Options = options;
        Parent = parent;
        Container = container;
        _groupOwner = groupOwner;
        EventLoop = parent?.EventLoop ?? groupOwner?.EventLoop ?? new DomEventLoop();
        Name = container?.GetAttributeValue("name") ?? name;
        if (options.ScriptEngine is { } scriptEngine)
        {
            EventLoop.AttachScriptEngine(scriptEngine);
        }

        if (parent is null && groupOwner is null && options.TimeProvider is { } timeProvider)
        {
            EventLoop.TimeProvider = timeProvider;
        }

        // The windows of the browsing context group receive the storage events of the shared local storage areas
        if (parent is null && groupOwner is null)
        {
            options.LocalStorage?.AddBrowsingContext(this);
        }

        // The display features split the viewport of the top-level browsing contexts
        if (parent is null)
        {
            options.ViewportSegments?.Provider?.Register(this);
        }

        // Create a new browsing context and document: the initial about:blank document has the origin and base URL of its creator
        creator ??= container?.NodeDocument;
        var document = Document.CreateHtmlDocument();
        document.Mode = DocumentMode.Quirks;
        document.IsInitialAboutBlank = true;
        document.OriginDocument = creator is null ? null : Document.GetOriginDocument(creator);

        // The sandboxing flags of the iframe or of the popup, and the CSP-derived sandboxing flags of the policy container
        // inherited from the creator (https://w3c.github.io/webappsec-csp/#sandbox-init), as for the about:blank documents of a
        // navigation: a popup that escapes the sandbox of its opener still inherits its CSP (WPT sandbox-inherit-to-blank-document-unsandboxed.html).
        // As in Chromium, the sandbox directive of the required CSP of the iframe (its csp attribute) applies too.
        var policyContainer = creator is null ? null : PolicyContainer.Clone(creator);
        var sandboxingFlags = GetIframeSandboxingFlags();
        if (policyContainer is not null)
        {
            sandboxingFlags |= GetContentSecurityPolicySandboxingFlags(policyContainer);
        }

        if (GetRequiredContentSecurityPolicy() is { } requiredPolicy && ContentSecurityPolicy.Parse(requiredPolicy, reportOnly: false, fromMeta: false).GetDirectiveValue("sandbox") is { } requiredSandbox)
        {
            sandboxingFlags |= Sandboxing.ParseSandboxingDirective(string.Join(' ', requiredSandbox));
        }

        document.ActiveSandboxingFlags = sandboxingFlags;
        document.ScriptingEnabled = ScriptingEnabled && (document.ActiveSandboxingFlags & SandboxingFlags.Scripts) == SandboxingFlags.None;
        if ((document.ActiveSandboxingFlags & SandboxingFlags.Origin) != SandboxingFlags.None)
        {
            document.OriginDocument = null;
            document.OpaqueOrigin = true;
        }

        document.AboutBaseUrl = creator?.DocumentBaseUrl;

        // The policy container of the creator, and the opener policy of the top-level document of a same-origin creator
        // (https://html.spec.whatwg.org/multipage/document-sequences.html#creating-a-new-browsing-context, steps 6 and 15)
        document.EmbedderPolicy = creator?.EmbedderPolicy ?? EmbedderPolicy.Default;
        document.DocumentIsolationPolicy = creator?.DocumentIsolationPolicy ?? EmbedderPolicyValue.UnsafeNone;
        document.IsCredentialless = IsCredentiallessNavigable;

        // https://html.spec.whatwg.org/multipage/document-sequences.html#creating-a-new-browsing-context: the permissions
        // policy of the navigable (the container policy of the iframe and the policy of its document)
        document.PermissionsPolicyRecord = PermissionsPolicyAlgorithms.CreateForNavigable(container, document.Origin, isContainerNavigation: true);
        document.ReportOnlyPermissionsPolicyRecord = document.PermissionsPolicyRecord;
        if (parent is null && creator is not null && OriginRecord.IsSameOrigin(creator.Origin, creator.TopLevelOrigin) && creator.BrowsingContext is { } creatorBrowsingContext)
        {
            document.OpenerPolicy = creatorBrowsingContext.Top.Document.OpenerPolicy;
            document.OpenerPolicyReportingDocument = creatorBrowsingContext.Top.Document.OpenerPolicyReportingDocument ?? creatorBrowsingContext.Top.Document;
        }

        // As in the browsers, the no-referrer policy of the creator applies (the specification always gives the URL of the creator)
        document.Referrer = creator is null or { ReferrerPolicy: "no-referrer" } ? "" : creator.Url;
        document.ReferrerPolicy = creator?.ReferrerPolicy ?? "";

        // https://html.spec.whatwg.org/multipage/document-sequences.html#creating-a-new-browsing-context, step 15: a clone of the
        // policy container of the creator (its CSP list applies to the initial about:blank document of an iframe or a popup)
        if (policyContainer is not null)
        {
            document.SetPolicyContainer(policyContainer);
        }

        UpgradeInsecureRequests.Inherit(document, container?.NodeDocument);

        // https://w3c.github.io/ServiceWorker/#control-and-use-window-client: the initial about:blank document is controlled by
        // the service worker of its creator when it has its origin (see InitializeServiceWorkerClient)
        if (creator is { ActiveServiceWorker: { } creatorController } && OriginRecord.IsSameOrigin(creator.Origin, document.Origin))
        {
            document.ActiveServiceWorker = creatorController;
        }

        document.InternalAncestorOriginObjects = CreateInternalAncestorOriginObjectsList(document, GetIframeElementReferrerPolicy());
        document.ReadyForPostLoadTasks = true;
        document.CustomElementRegistryStorage = new CustomElementRegistry(document);

        // Populate with html/head/body (https://html.spec.whatwg.org/multipage/document-lifecycle.html#populate-with-html/head/body)
        var html = document.CreateElementNS(Namespaces.Html, "html");
        html.AppendNode(document.CreateElementNS(Namespaces.Html, "head"));
        html.AppendNode(document.CreateElementNS(Namespaces.Html, "body"));
        document.AppendNode(html);

        // https://html.spec.whatwg.org/multipage/document-sequences.html#creating-a-new-browsing-context: the agent of the creator's origin.
        // The group of an auxiliary browsing context with an opener (the group of its opener) is set after the constructor; a
        // top-level browsing context without opener is in a new group.
        var group = parent is not null ? Group : groupOwner is not null ? creator?.BrowsingContext?.Group : null;
        var window = new Window(document, options, EventLoop) { AgentCluster = (group ?? Group).AgentClusters.Obtain(document.Origin, requestsOriginKeyed: false, group is not null && group.CrossOriginIsolationMode != CrossOriginIsolationMode.None) };
        CreateNavigationTimingEntry(document, window, DocumentLoadTimingInfo.CreateImmediate(window.TimeOriginTimestamp), bodySize: 0, status: 200, headers: []);
        Activate(document, window, NavigationHistoryBehavior.Push, srcdoc: null);

        // https://html.spec.whatwg.org/multipage/document-sequences.html#creating-a-new-browsing-context: "Completely finish
        // loading document" (the navigable has no container yet, so no load event is fired): e.g. the refresh of a meta
        // element inserted in the initial about:blank document comes due
        document.CompletelyLoaded = true;
    }

    /// <summary>Gets the options of the browsing context.</summary>
    public BrowsingContextOptions Options { get; }

    /// <summary>Gets the parent browsing context (https://html.spec.whatwg.org/multipage/document-sequences.html#nav-parent), or null for a top-level browsing context.</summary>
    public BrowsingContext? Parent { get; private set; }

    /// <summary>Gets the element that contains this browsing context (https://html.spec.whatwg.org/multipage/document-sequences.html#nav-container), or null for a top-level browsing context.</summary>
    public Element? Container { get; }

    /// <summary>The broadcast channels of the windows and the workers of the browsing context group (used by the group owner), in creation order. The list is locked: the workers use it from their threads.</summary>
    private LockManagerMap? _lockManagers;

    /// <summary>The lock managers of the browsing context group (https://w3c.github.io/web-locks/#lock-managers), shared by its windows and their workers.</summary>
    internal LockManagerMap LockManagers => ReferenceEquals(GroupOwner, this) ? LazyInitializer.EnsureInitialized(ref _lockManagers) : GroupOwner.LockManagers;

    internal List<BroadcastChannel> BroadcastChannels => ReferenceEquals(GroupOwner, this) ? LazyInitializer.EnsureInitialized(ref _broadcastChannels) : GroupOwner.BroadcastChannels;

    /// <summary>The blob URL store of the browsing context group (used by the group owner).</summary>
    internal BlobUrlStore BlobUrls => ReferenceEquals(GroupOwner, this) ? LazyInitializer.EnsureInitialized(ref _blobUrls) : GroupOwner.BlobUrls;

    /// <summary>
    /// The agent clusters of the browsing context group: a popup opened with <c>noopener</c> is in a new group, so it does not
    /// share the agent clusters of its opener, even if the same group owner keeps both alive.
    /// </summary>
    internal AgentClusterMap AgentClusters => Group.AgentClusters;

    /// <summary>
    /// The storage shed of the local storage areas (https://storage.spec.whatwg.org/#user-agent-storage-shed):
    /// <see cref="BrowsingContextOptions.LocalStorage"/>, or the shed of the browsing context created by the application
    /// that owns the group.
    /// </summary>
    internal StorageShed LocalStorageShed => Options.LocalStorage ?? (ReferenceEquals(GroupOwner, this) ? _localStorageShed ??= CreateLocalStorageShed() : GroupOwner.LocalStorageShed);

    /// <summary>
    /// The storage of the IndexedDB databases: <see cref="BrowsingContextOptions.IndexedDB"/>, or the in-memory backend of the
    /// browsing context created by the application that owns the group.
    /// </summary>
    internal IndexedDBBackend IndexedDBBackend => Options.IndexedDB ?? (ReferenceEquals(GroupOwner, this) ? LazyInitializer.EnsureInitialized(ref _indexedDBBackend, static () => new InMemoryIndexedDBBackend()) : GroupOwner.IndexedDBBackend);

    /// <summary>
    /// The storage of the caches of the Cache API: <see cref="BrowsingContextOptions.CacheStorage"/>, or the in-memory
    /// backend of the browsing context created by the application that owns the group.
    /// </summary>
    internal CacheStorageBackend CacheStorageBackend => Options.CacheStorage ?? (ReferenceEquals(GroupOwner, this) ? LazyInitializer.EnsureInitialized(ref _cacheStorageBackend, static () => new InMemoryCacheStorageBackend()) : GroupOwner.CacheStorageBackend);

    /// <summary>
    /// The storage of the persistent key sessions: <see cref="BrowsingContextOptions.MediaKeysStorage"/>, or the in-memory
    /// backend of the browsing context created by the application that owns the group.
    /// </summary>
    internal MediaKeysStorageBackend MediaKeysStorageBackend => Options.MediaKeysStorage ?? (ReferenceEquals(GroupOwner, this) ? LazyInitializer.EnsureInitialized(ref _mediaKeysStorageBackend, static () => new InMemoryMediaKeysStorageBackend()) : GroupOwner.MediaKeysStorageBackend);

    /// <summary>
    /// The storage of the origin private file systems: <see cref="BrowsingContextOptions.FileSystem"/>, or the in-memory
    /// backend of the browsing context created by the application that owns the group.
    /// </summary>
    internal FileSystemBackend FileSystemBackend => Options.FileSystem ?? (ReferenceEquals(GroupOwner, this) ? LazyInitializer.EnsureInitialized(ref _fileSystemBackend, static () => new InMemoryFileSystemBackend()) : GroupOwner.FileSystemBackend);

    /// <summary>The storage keys whose local storage bucket is persistent (https://storage.spec.whatwg.org/#bucket-mode), for the browsing context group.</summary>
    internal StoragePersistenceState StoragePersistence => ReferenceEquals(GroupOwner, this) ? LazyInitializer.EnsureInitialized(ref _storagePersistence, static () => new StoragePersistenceState()) : GroupOwner.StoragePersistence;

    /// <summary>
    /// The storage of the service worker registrations: <see cref="BrowsingContextOptions.ServiceWorkers"/>, or the in-memory
    /// backend of the browsing context created by the application that owns the group.
    /// </summary>
    internal ServiceWorkerBackend ServiceWorkerBackend => Options.ServiceWorkers ?? (ReferenceEquals(GroupOwner, this) ? LazyInitializer.EnsureInitialized(ref _serviceWorkerBackend, static () => new InMemoryServiceWorkerBackend()) : GroupOwner.ServiceWorkerBackend);

    /// <summary>The storage shed of the session storage areas of a top-level traversable (https://storage.spec.whatwg.org/#traversable-navigable-storage-shed).</summary>
    internal StorageShed SessionStorageShed => Parent is null ? _sessionStorageShed ??= new StorageShed() : Top.SessionStorageShed;

    private StorageShed CreateLocalStorageShed()
    {
        var shed = new StorageShed();
        shed.AddBrowsingContext(this);
        return shed;
    }

    /// <summary>Whether the documents of the navigable get an opaque origin (the sandboxed origin browsing context flag, e.g. an iframe sandboxed without allow-same-origin).</summary>
    internal bool HasSandboxedOriginFlag => (GetIframeSandboxingFlags() & SandboxingFlags.Origin) != SandboxingFlags.None;

    /// <summary>
    /// The sandboxing flags of the documents of the navigable (https://html.spec.whatwg.org/multipage/browsers.html#determining-the-creation-sandboxing-flags):
    /// the iframe sandboxing flag set of an iframe container (its sandbox attribute) and the flags of the active document of
    /// the parent, or the popup sandboxing flag set of a top-level browsing context (the flags of the document that opened it,
    /// when they propagate to the auxiliary browsing contexts).
    /// </summary>
    private SandboxingFlags GetIframeSandboxingFlags()
    {
        var flags = Container is HtmlIFrameElement iframe && iframe.GetAttributeValue("sandbox") is { } sandbox ? Sandboxing.ParseSandboxingDirective(sandbox) : SandboxingFlags.None;
        if (Parent is { } parent)
        {
            flags |= parent.Document.ActiveSandboxingFlags;
        }
        else
        {
            flags |= _popupSandboxingFlags;
        }

        return flags;
    }

    // The browsing context group (https://html.spec.whatwg.org/multipage/document-sequences.html#browsing-context-group): the
    // top-level browsing context created by the application owns the group, and the auxiliary browsing contexts (window.open,
    // the _blank targets) belong to its group: they share its event loop, and are destroyed with it.
    private readonly BrowsingContext? _groupOwner;
    private readonly SandboxingFlags _popupSandboxingFlags;
    private List<BrowsingContext>? _auxiliaryBrowsingContexts;

    /// <summary>The top-level browsing context created by the application that owns the browsing context group.</summary>
    internal BrowsingContext GroupOwner => Top._groupOwner ?? Top;

    /// <summary>Gets whether the browsing context is an auxiliary browsing context (https://html.spec.whatwg.org/multipage/document-sequences.html#auxiliary-browsing-context), created by <c>window.open()</c> or a <c>_blank</c> target.</summary>
    public bool IsAuxiliary => _groupOwner is not null;

    /// <summary>
    /// Gets whether the browsing context was requested as a popup by the features of <c>window.open()</c>
    /// (https://html.spec.whatwg.org/multipage/document-sequences.html#is-popup). It only changes the <c>visible</c> attribute
    /// of the <see cref="BarProp"/> objects of the windows (e.g. <c>window.menubar.visible</c>).
    /// </summary>
    public bool IsPopup { get; internal set; }

    /// <summary>The smallest width and height of the viewport of a popup, in CSS pixels (as in the browsers).</summary>
    private const int MinimumPopupViewportSize = 100;

    /// <summary>
    /// The size of the viewport and the position on the screen of the client window of a top-level browsing context created
    /// by <c>window.open()</c> with the <c>width</c>, <c>height</c>, <c>left</c> and <c>top</c> features, or null: the
    /// viewport of the options, at the origin of the screen.
    /// </summary>
    internal int? ClientWindowViewportWidth { get; private set; }

    internal int? ClientWindowViewportHeight { get; private set; }

    internal int ClientWindowLeft { get; private set; }

    internal int ClientWindowTop { get; private set; }

    /// <summary>
    /// https://drafts.csswg.org/cssom-view/#set-up-browsing-context-features: sizes and moves the client window of a new
    /// top-level browsing context. Nothing is displayed: the screen is the viewport of the options, and the client window
    /// has no decoration. The values are clamped so that the viewport is not smaller than the one of the popups of the
    /// browsers (100 CSS pixels) and the position is not negative; the window is not kept inside the screen.
    /// </summary>
    internal void SetUpFeatures(Dictionary<string, string> tokenizedFeatures)
    {
        if (tokenizedFeatures.TryGetValue("left", out var left))
        {
            ClientWindowLeft = Math.Max(0, WindowFeatures.ParseInteger(left));
        }

        if (tokenizedFeatures.TryGetValue("top", out var top))
        {
            ClientWindowTop = Math.Max(0, WindowFeatures.ParseInteger(top));
        }

        // A width or a height of 0 (also an error) keeps the default size
        if (tokenizedFeatures.TryGetValue("width", out var width) && WindowFeatures.ParseInteger(width) is not 0 and var parsedWidth)
        {
            ClientWindowViewportWidth = Math.Max(MinimumPopupViewportSize, parsedWidth);
        }

        if (tokenizedFeatures.TryGetValue("height", out var height) && WindowFeatures.ParseInteger(height) is not 0 and var parsedHeight)
        {
            ClientWindowViewportHeight = Math.Max(MinimumPopupViewportSize, parsedHeight);
        }
    }

    /// <summary>
    /// Whether the top-level browsing context was created by <c>window.open()</c> (with or without opener): the scripts of its
    /// documents may move and resize its client window (https://drafts.csswg.org/cssom-view/#dom-window-moveto).
    /// </summary>
    internal bool IsCreatedByScript { get; set; }

    /// <summary>Moves the client window (<c>window.moveTo()</c>): the position is not negative, the window is not kept inside the screen.</summary>
    internal void MoveClientWindow(int x, int y)
    {
        ClientWindowLeft = Math.Max(0, x);
        ClientWindowTop = Math.Max(0, y);
        OnClientWindowChanged();
    }

    /// <summary>
    /// Resizes the client window (<c>window.resizeTo()</c>): the client window has no decoration, so its viewport gets the
    /// size, not smaller than the one of the popups of the browsers. The media queries are evaluated again, and the
    /// <c>resize</c> event is fired at its window by the next rendering update.
    /// </summary>
    internal void ResizeClientWindow(int width, int height)
    {
        width = Math.Max(MinimumPopupViewportSize, width);
        height = Math.Max(MinimumPopupViewportSize, height);
        if (IsDestroyed || (ClientWindowViewportWidth == width && ClientWindowViewportHeight == height))
            return;

        OnViewportSizeChanging();
        ClientWindowViewportWidth = width;
        ClientWindowViewportHeight = height;
        foreach (var navigable in GetInclusiveDescendantNavigables())
        {
            navigable.Document.InvalidateLayout();
        }

        EventLoop.RequestRenderingOpportunity(Document);
        OnClientWindowChanged();
    }

    /// <summary>Called before the size of the viewport changes: the windows remember the size of their viewport for their resize event.</summary>
    private void OnViewportSizeChanging()
    {
        foreach (var navigable in GetInclusiveDescendantNavigables())
        {
            navigable.Document.RelevantWindow?.OnViewportSizeChanging();
        }
    }

    /// <summary>
    /// The size of the viewport while the documents of the top-level browsing context are displayed fullscreen (the answer of
    /// <see cref="BrowsingContextOptions.EnterFullscreen"/>), or null: the viewport of the options.
    /// </summary>
    internal FullscreenViewportSize? FullscreenViewportSize { get; private set; }

    private bool _isFullscreen;

    /// <summary>The timestamp of the first keydown event of the Escape key that is held while the keyboard lock of the fullscreen element is active, or null.</summary>
    internal long? EscapeKeyHeldSince { get; set; }

    /// <summary>
    /// https://fullscreen.spec.whatwg.org/#dom-element-requestfullscreen: "resize pendingDoc's node navigable's top-level
    /// traversable's active document's viewport's dimensions". Nothing is displayed: the host is asked for the size of the
    /// screen (<see cref="BrowsingContextOptions.EnterFullscreen"/>), and the viewport keeps its size by default.
    /// </summary>
    internal void EnterFullscreen(FullscreenOptions options)
    {
        if (IsDestroyed)
            return;

        // https://w3c.github.io/window-management/#api-element-requestfullscreen-method-definition-changes: the client window
        // moves to the target screen, whose size is the size of the viewport, also when it is already fullscreen
        var target = WindowScreens.GetTargetScreen(Document, options.Screen);
        if (_isFullscreen)
        {
            if (target is { } targetScreen)
            {
                PlaceClientWindow(targetScreen.Left, targetScreen.Top);
                SetFullscreenViewportSize(Options.EnterFullscreen?.Invoke(CallbackContext.For(this), options) ?? new FullscreenViewportSize(targetScreen.Width, targetScreen.Height));
                OnClientWindowChanged();
            }

            return;
        }

        _isFullscreen = true;
        _clientWindowPositionBeforeFullscreen = (ClientWindowLeft, ClientWindowTop);
        if (target is { } screen)
        {
            PlaceClientWindow(screen.Left, screen.Top);
        }

        var size = Options.EnterFullscreen?.Invoke(CallbackContext.For(this), options);
        SetFullscreenViewportSize(size ?? (target is { } fullscreenScreen ? new FullscreenViewportSize(fullscreenScreen.Width, fullscreenScreen.Height) : null));
        OnClientWindowChanged();
    }

    /// <summary>The position of the client window before it was moved to the screen of a fullscreen request.</summary>
    private (int Left, int Top)? _clientWindowPositionBeforeFullscreen;

    /// <summary>Places the client window at a position of the virtual screen arrangement (a screen, whose coordinates may be negative).</summary>
    private void PlaceClientWindow(int left, int top)
    {
        ClientWindowLeft = left;
        ClientWindowTop = top;
    }

    /// <summary>The client window moved or was resized: the windows of the browsing context compare their current screen with the one they observed.</summary>
    internal void OnClientWindowChanged()
    {
        if (IsDestroyed)
            return;

        foreach (var navigable in GetInclusiveDescendantNavigables())
        {
            navigable.Document.RelevantWindow?.ScreensStateOrNull?.QueueUpdate();
        }
    }

    /// <summary>https://fullscreen.spec.whatwg.org/#exit-fullscreen: "resize doc's viewport to its "normal" dimensions".</summary>
    internal void ExitFullscreen()
    {
        if (!_isFullscreen)
            return;

        _isFullscreen = false;
        if (!IsDestroyed)
        {
            Options.ExitFullscreen?.Invoke(CallbackContext.For(this));

            // https://w3c.github.io/screen-orientation/#interaction-with-fullscreen-api: "when a document exits fullscreen, it
            // also runs the fully unlock the screen orientation steps"
            ScreenOrientationModel.FullyUnlock(Document);
        }

        if (_clientWindowPositionBeforeFullscreen is { } position)
        {
            PlaceClientWindow(position.Left, position.Top);
            _clientWindowPositionBeforeFullscreen = null;
        }

        SetFullscreenViewportSize(null);
        OnClientWindowChanged();
    }

    private ViewportOptions? _viewport;

    /// <summary>
    /// Gets or sets the virtual viewport of the top-level browsing context and the preferences of the user: the size of the
    /// viewport, the device pixel ratio, the media type and the user preference media features (e.g.
    /// <c>prefers-color-scheme</c>). It is <see cref="BrowsingContextOptions.Viewport"/> until it is set (e.g. as
    /// <c>page.setViewportSize()</c> and <c>page.emulateMedia()</c> of Playwright). A new value applies to the documents of the
    /// browsing context and of its nested browsing contexts: the media queries are evaluated again, the documents are laid
    /// out again, and the <c>resize</c> event is fired at the next rendering opportunity.
    /// </summary>
    /// <exception cref="InvalidOperationException">The browsing context is a nested browsing context: its viewport is the content box of its container.</exception>
    public ViewportOptions Viewport
    {
        get
        {
            var top = Top;
            return top._viewport ?? top.Options.Viewport ?? ViewportOptions.Default;
        }
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (Parent is not null)
                throw new InvalidOperationException("The viewport of a nested browsing context is the content box of its container");

            if (value == Viewport)
                return;

            // The environment of the documents is evaluated again (see StyleEngine.CreateEnvironment), and the resize steps of the
            // next rendering update fire the resize event
            if (!IsDestroyed)
            {
                OnViewportSizeChanging();
            }

            _viewport = value;
            if (!IsDestroyed)
            {
                foreach (var navigable in GetInclusiveDescendantNavigables())
                {
                    navigable.Document.InvalidateLayout();
                }

                EventLoop.RequestRenderingOpportunity(Document);
                OnClientWindowChanged();
            }
        }
    }

    private bool _isOffline;

    /// <summary>
    /// Gets or sets whether the user agent is offline (as the <c>offline</c> option of Playwright): <c>navigator.onLine</c>
    /// returns false, and the <c>offline</c> event (or <c>online</c> when it changes back) is fired at the windows of the
    /// browsing context and of its nested browsing contexts. The requests are not blocked: a <see cref="DocumentLoader"/> fails
    /// them (returns null). The value is the one of the top-level browsing context.
    /// </summary>
    public bool IsOffline
    {
        get => Top._isOffline;
        set
        {
            var top = Top;
            if (top._isOffline == value)
                return;

            top._isOffline = value;
            if (top.IsDestroyed)
                return;

            // https://html.spec.whatwg.org/multipage/system-state.html#navigator.online: "the user agent must queue a global task on
            // the networking task source given the global object to fire an event named online or offline"
            var type = value ? "offline" : "online";
            foreach (var navigable in top.GetInclusiveDescendantNavigables())
            {
                if (navigable.Document.RelevantWindow is { } window)
                {
                    navigable.Document.QueueGlobalTask(() => window.FireEvent(new Event(type)));
                }
            }
        }
    }

    private void SetFullscreenViewportSize(FullscreenViewportSize? size)
    {
        if (FullscreenViewportSize == size)
            return;

        // The environment of the documents is evaluated again (see StyleEngine.CreateEnvironment), and the resize steps of the
        // next rendering update fire the resize event
        if (!IsDestroyed)
        {
            OnViewportSizeChanging();
        }

        FullscreenViewportSize = size;
        if (!IsDestroyed)
        {
            Document.InvalidateLayout();
            EventLoop.RequestRenderingOpportunity(Document);
        }
    }

    /// <summary>https://html.spec.whatwg.org/multipage/browsers.html#one-permitted-sandboxed-navigator: the sandboxed navigable that opened this popup, or null.</summary>
    internal BrowsingContext? OnePermittedSandboxedNavigator { get; private set; }

    /// <summary>Gets the opener browsing context of an auxiliary browsing context (https://html.spec.whatwg.org/multipage/document-sequences.html#opener-browsing-context), or null.</summary>
    public BrowsingContext? Opener { get; internal set; }

    /// <summary>
    /// Gets the browsing context whose document created this auxiliary browsing context (<c>window.open()</c>, a link or a form
    /// with a <c>_blank</c> target), even when it has no opener (<c>noopener</c>, the default of the <c>_blank</c> links): the
    /// tab that opened the popup, as the browsers show it. It is null for the browsing contexts created by the application.
    /// </summary>
    public BrowsingContext? CreatorBrowsingContext { get; private set; }

    /// <summary>
    /// Whether the document that created this auxiliary browsing context was a secure context, or null without creator: the
    /// initial about:blank document of the browsing context has the top-level creation URL of its creator
    /// (https://html.spec.whatwg.org/multipage/document-sequences.html#creating-a-new-browsing-context), which decides whether
    /// it is a secure context (https://html.spec.whatwg.org/multipage/webappapis.html#secure-context).
    /// </summary>
    internal bool? CreatorIsSecureContext { get; private set; }

    /// <summary>The descendant navigables of the navigable, in tree order (https://html.spec.whatwg.org/multipage/document-sequences.html#descendant-navigables).</summary>
    internal IEnumerable<BrowsingContext> GetDescendantNavigables()
    {
        foreach (var child in Children)
        {
            yield return child;
            foreach (var descendant in child.GetDescendantNavigables())
            {
                yield return descendant;
            }
        }
    }

    /// <summary>The navigable and its descendant navigables, in tree order.</summary>
    internal IEnumerable<BrowsingContext> GetInclusiveDescendantNavigables()
    {
        yield return this;
        foreach (var descendant in GetDescendantNavigables())
        {
            yield return descendant;
        }
    }

    /// <summary>The top-level browsing contexts of the group: the group owner and its auxiliary browsing contexts.</summary>
    internal IEnumerable<BrowsingContext> GetGroupTopLevelBrowsingContexts()
    {
        var owner = GroupOwner;
        yield return owner;
        if (owner._auxiliaryBrowsingContexts is { } auxiliaries)
        {
            foreach (var auxiliary in auxiliaries.ToArray())
            {
                yield return auxiliary;
            }
        }
    }

    /// <summary>
    /// Creates an auxiliary browsing context in the group of this browsing context
    /// (https://html.spec.whatwg.org/multipage/document-sequences.html#creating-a-new-auxiliary-browsing-context): its
    /// initial about:blank document has the origin of the opener, or an opaque origin without opener.
    /// </summary>
    internal BrowsingContext CreateAuxiliaryBrowsingContext(string name, Document? opener, SandboxingFlags popupSandboxingFlags = SandboxingFlags.None, BrowsingContext? creator = null, Document? initialDocumentCreator = null)
    {
        var owner = GroupOwner;
        var context = new BrowsingContext(Options, parent: null, container: null, owner, opener is null ? null : initialDocumentCreator ?? opener, name, popupSandboxingFlags)
        {
            Opener = opener?.BrowsingContext,
            CreatorBrowsingContext = creator ?? opener?.BrowsingContext,
            CreatorIsSecureContext = (creator ?? opener?.BrowsingContext)?.Document.RelevantWindow?.IsSecureContext,
        };

        // https://html.spec.whatwg.org/multipage/document-sequences.html#creating-a-new-auxiliary-browsing-context: the group
        // of the opener (a browsing context without opener is in the new group created by the constructor)
        if (opener is not null)
        {
            context._group = Group;
        }

        // https://html.spec.whatwg.org/multipage/document-sequences.html#creating-a-new-auxiliary-browsing-context: the virtual
        // browsing context group ID of the top-level browsing context of the opener, and the opener origin at creation
        if (opener?.BrowsingContext is { } openerBrowsingContext)
        {
            context.ActiveBrowsingContext.VirtualGroupId = openerBrowsingContext.Top.ActiveBrowsingContext.VirtualGroupId;
            context.ActiveBrowsingContext.OpenerOriginAtCreation = opener.Origin;
        }

        (owner._auxiliaryBrowsingContexts ??= []).Add(context);

        // https://html.spec.whatwg.org/multipage/document-sequences.html#creating-a-new-top-level-traversable: the session
        // storage of the top-level traversable of the opener is copied (legacy-clone a traversable storage shed)
        if (opener?.BrowsingContext is { } openerNavigable)
        {
            openerNavigable.Top.SessionStorageShed.CopyTo(context.SessionStorageShed);
        }

        Options.BrowsingContextCreated?.Invoke(CallbackContext.For(context));
        return context;
    }

    /// <summary>
    /// Whether the navigable has <see cref="MaxDescendantNavigables"/> descendant navigables, counting the child navigables of
    /// the active documents (the containers in shadow trees included).
    /// </summary>
    private static bool HasMaxDescendantNavigables(BrowsingContext top)
    {
        var count = 0;
        var pending = new Stack<BrowsingContext>();
        pending.Push(top);
#pragma warning disable CA2000 // The navigables are owned by their parents, not by this loop
        while (pending.TryPop(out var navigable))
        {
            if (navigable.Document.ChildNavigables is not { } children)
                continue;

            foreach (var child in children)
            {
                if (child.IsDestroyed)
                    continue;

                if (++count >= MaxDescendantNavigables)
                    return true;

                pending.Push(child);
            }
        }
#pragma warning restore CA2000

        return false;
    }

    /// <summary>The number of ancestors of the navigable.</summary>
    private int GetNestingDepth()
    {
        var depth = 0;
        for (var current = Parent; current is not null; current = current.Parent)
        {
            depth++;
        }

        return depth;
    }

    /// <summary>
    /// Whether the navigation of a child navigable to <paramref name="url"/> would nest a document in itself more than once.
    /// The specification only prevents an iframe from loading the URL of an ancestor through its src attribute, but the
    /// browsers allow one level of self-reference and block the next one for any navigation started by a document (e.g. an
    /// about:blank iframe that a document navigates to a relative URL, such as "#", resolved against its own URL).
    /// </summary>
    private bool IsSelfReferentialNavigation(UrlRecord url, Document? sourceDocument, PostResource? postResource)
    {
        // As in the browsers, the about: URLs cannot nest endlessly, the frames loaded with POST requests are exempted, and
        // so are the navigations started by the user agent
        if (Parent is null || sourceDocument is null || postResource is not null || url.Scheme == "about")
            return false;

        return IsUrlRepeatedInInclusiveAncestors(Parent, url);
    }

    /// <summary>
    /// Whether more than one of the inclusive ancestor navigables of <paramref name="navigable"/> display
    /// <paramref name="url"/>, ignoring the fragments. A child navigable of <paramref name="navigable"/> that loads
    /// <paramref name="url"/> would nest the document in itself more than once, which the browsers block.
    /// </summary>
    internal static bool IsUrlRepeatedInInclusiveAncestors(BrowsingContext? navigable, UrlRecord url)
    {
        var foundSelfReference = false;
        for (var ancestor = navigable; ancestor is not null; ancestor = ancestor.Parent)
        {
            if (UrlEquals(ancestor.Document.UrlRecord, url, excludeFragments: true))
            {
                if (foundSelfReference)
                    return true;

                foundSelfReference = true;
            }
        }

        return false;
    }

    /// <summary>The coordinator of the digital credential requests of the documents of a top-level browsing context.</summary>
    internal DigitalCredential.Coordinator DigitalCredentialCoordinator => field ??= new();

    /// <summary>The font files loaded by the documents and the workers of the top-level browsing context.</summary>
    /// <remarks>The workers read it on their own threads.</remarks>
    internal Css.Fonts.WebFontFileCache WebFontFiles => Parent is null ? LazyInitializer.EnsureInitialized(ref field, static () => new()) : Top.WebFontFiles;

    /// <summary>The decoded images of the page of a top-level browsing context, used by its descendants too (see <see cref="Document.DecodedImages"/>).</summary>
    internal Rendering.DecodedImageCache DecodedImages { get; } = new();

    /// <summary>Gets the top-level browsing context (https://html.spec.whatwg.org/multipage/document-sequences.html#nav-top).</summary>
    public BrowsingContext Top
    {
        get
        {
            var result = this;
            while (result.Parent is not null)
            {
                result = result.Parent;
            }

            return result;
        }
    }

    private bool _isScriptExecutionDisabled;

    /// <summary>
    /// Gets or sets whether the host disabled the scripts of the page at runtime, as the developer tools of the browsers do
    /// (<c>Emulation.setScriptExecutionDisabled</c>): the scripts of the documents of the page, their event handlers and
    /// their timers do not run anymore, and the next documents are parsed with scripting disabled. The host can still
    /// evaluate scripts. The value is the one of the top-level browsing context.
    /// </summary>
    internal bool IsScriptExecutionDisabled
    {
        get => Top._isScriptExecutionDisabled;
        set => Top._isScriptExecutionDisabled = value;
    }

    /// <summary>Gets whether scripting is enabled for the documents of the browsing context (https://html.spec.whatwg.org/multipage/webappapis.html#concept-bc-noscript).</summary>
    internal bool ScriptingEnabled => Options.ScriptingEnabled && !IsScriptExecutionDisabled;

    private UserInput? _input;

    /// <summary>
    /// Gets the input devices of the user of the top-level browsing context: the entry point of a host application that
    /// injects the pointer and wheel input of the user (see <see cref="UserInput"/>). The nested browsing contexts share
    /// the input devices of their top-level browsing context.
    /// </summary>
    public UserInput Input
    {
        get
        {
            var top = Top;
            return top._input ??= new UserInput(top);
        }
    }

    /// <summary>The input devices of the top-level browsing context once they were used, else null.</summary>
    internal UserInput? InputOrNull => _input;

    /// <summary>Gets the active document (https://html.spec.whatwg.org/multipage/document-sequences.html#nav-document).</summary>
    public Document Document { get; private set; } = null!;

    /// <summary>Gets the active window (https://html.spec.whatwg.org/multipage/document-sequences.html#nav-window).</summary>
    public Window Window => Document.RelevantWindow!;

    /// <summary>Gets or sets the target name (https://html.spec.whatwg.org/multipage/document-sequences.html#nav-target).</summary>
    public string Name
    {
        get;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
        }
    }

    /// <summary>Gets the browsing contexts of the <c>iframe</c> and <c>frame</c> elements of the active document, in tree order (https://html.spec.whatwg.org/multipage/document-sequences.html#document-tree-child-navigables).</summary>
    public IReadOnlyList<BrowsingContext> Children => Document.GetDocumentTreeChildNavigables();

    /// <summary>Gets whether the browsing context was destroyed (e.g. its <c>iframe</c> was removed from the document).</summary>
    public bool IsDestroyed { get; private set; }

    /// <summary>https://html.spec.whatwg.org/multipage/document-sequences.html#is-closing</summary>
    internal bool IsClosing { get; set; }

    /// <summary>https://html.spec.whatwg.org/multipage/document-sequences.html#is-delaying-load-events</summary>
    internal bool IsDelayingLoadEvents { get; private set; }

    /// <summary>
    /// Gets or sets whether the top-level browsing context is visible to the user: its system visibility state
    /// (https://html.spec.whatwg.org/multipage/interaction.html#system-visibility-state). The host sets it to false when its
    /// window is minimized, when its tab is in the background or when another window covers it: the visibility state of the
    /// documents of the top-level browsing context and of its nested browsing contexts (<c>document.visibilityState</c>,
    /// <c>document.hidden</c>) is then updated from tasks of the event loop, which fire <c>visibilitychange</c>. The nested
    /// browsing contexts share the state of their top-level browsing context. The default is true. A prerendering traversable
    /// is never visible (https://wicg.github.io/nav-speculation/prerendering.html#prerendering-traversable): its documents get
    /// the state of the navigable that activates them.
    /// </summary>
    public bool IsVisible
    {
        get => Top is { _isVisible: true, IsPrerendering: false };
        set
        {
            var top = Top;
            if (top._isVisible == value)
                return;

            top._isVisible = value;
            if (top.IsPrerendering)
                return;

            if (!value)
            {
                // https://w3c.github.io/pointerlock/#requirements: "Pointer lock must be exited if [...] the user agent,
                // window, or tab loses focus"
                PointerLockModel.ExitByUserAgent(top);
            }

            foreach (var navigable in top.GetDescendantNavigables().Prepend(top))
            {
                // Queue a global task on the user interaction task source to update the visibility state of the document
                var document = navigable.Document;
                document.RelevantWindow?.QueueGlobalTask(() =>
                {
                    if (ReferenceEquals(navigable.Document, document) && !document.IsUnloaded)
                    {
                        document.UpdateVisibilityState(value);
                    }
                });
            }
        }
    }

    private bool _isVisible = true;

    /// <summary>
    /// Gets or sets whether the top-level browsing context is frozen (https://wicg.github.io/page-lifecycle/#change-the-frozenness-of-a-top-level-document):
    /// the host freezes a tab that is in the background to save resources, as the browsers do. Freezing fires the
    /// <c>freeze</c> event at the documents of the top-level browsing context and of its nested browsing contexts, pauses
    /// their media elements, then stops running their tasks and their timers until the browsing context is resumed (the
    /// tasks are deferred, not lost); resuming fires the <c>resume</c> event. The documents are updated from a task of the
    /// event loop. The nested browsing contexts share the state of their top-level browsing context. The default is false.
    /// The documents of the iframes are also frozen while their permissions policy disables
    /// <c>execution-while-not-rendered</c> and the iframe is not rendered, or disables <c>execution-while-out-of-viewport</c>
    /// and the iframe is out of the viewport.
    /// </summary>
    public bool IsFrozen
    {
        get => Top._isFrozen;
        set
        {
            var top = Top;
            if (top._isFrozen == value)
                return;

            top._isFrozen = value;
            EventLoop.QueueTask(() =>
            {
                if (top.IsDestroyed || top._isFrozen != value)
                    return;

                // The top-level document first, then the documents of the descendant navigables
                foreach (var navigable in top.GetDescendantNavigables().Prepend(top).ToArray())
                {
                    var document = navigable.Document;
                    if (!navigable.IsDestroyed && !document.IsUnloaded && document.IsFullyActive)
                    {
                        document.ChangeFrozenness(value);
                    }
                }
            });
        }
    }

    private bool _isFrozen;

    /// <summary>
    /// Discards the top-level browsing context to save resources, then loads its active session history entry again, as a
    /// browser does when the user goes back to a tab that it discarded (https://wicg.github.io/page-lifecycle/#discarding):
    /// the new document has <c>document.wasDiscarded</c> set to true. The documents are unloaded as by a reload, and the
    /// document is loaded again by <see cref="BrowsingContextOptions.DocumentLoader"/>, from a task of the event loop.
    /// </summary>
    /// <exception cref="InvalidOperationException">The browsing context is not a top-level browsing context.</exception>
    public void Discard()
    {
        if (Parent is not null)
            throw new InvalidOperationException("Only a top-level browsing context can be discarded");

        IsFrozen = false;
        _wasDiscarded = true;
        ReloadNavigable(userInvolvement: UserNavigationInvolvement.BrowserUI);
    }

    /// <summary>Whether the browsing context was discarded (<see cref="Discard"/>): the next document it creates has <c>wasDiscarded</c> set.</summary>
    private bool _wasDiscarded;

    /// <summary>
    /// Gets or sets whether the top-level browsing context has the system focus
    /// (https://html.spec.whatwg.org/multipage/interaction.html#tlbc-system-focus): whether its window is the active window of
    /// the user. The host sets it when its window is activated or deactivated: the focused element and the window of its
    /// document get <c>blur</c> when the focus is lost and <c>focus</c> when it comes back, <c>document.hasFocus()</c> is false
    /// meanwhile, and the scripts still move the focus, without focus events. One top-level browsing context of a group has
    /// the system focus at a time: a new auxiliary browsing context (<c>window.open()</c>) takes it, and gives it back to its
    /// opener when it is closed. The nested browsing contexts share the state of their top-level browsing context. The
    /// default is true. A prerendering traversable never has the system focus
    /// (https://wicg.github.io/nav-speculation/prerendering.html#interaction-with-system-focus).
    /// </summary>
    public bool HasSystemFocus
    {
        get => Top._hasSystemFocus;
        set => Top.SetSystemFocus(value);
    }

    private bool _hasSystemFocus = true;

    private void SetSystemFocus(bool value)
    {
        if (_hasSystemFocus == value || IsDestroyed || IsPrerendering)
            return;

        if (value)
        {
            // The window of another top-level browsing context of the group is no longer the active window
            foreach (var other in GetGroupTopLevelBrowsingContexts())
            {
                if (!ReferenceEquals(other, this))
                {
                    other.SetSystemFocus(false);
                }
            }
        }

        _hasSystemFocus = value;

        // The caret is only painted in a window that has the system focus
        var focusedArea = FocusModel.GetCurrentlyFocusedArea(Document);
        (focusedArea as Document ?? focusedArea.NodeDocument).OnCaretChanged();
        if (!value)
        {
            // https://w3c.github.io/pointerlock/#requirements: the pointer lock is exited when the window loses the focus
            PointerLockModel.ExitByUserAgent(this);
        }

        FocusModel.OnSystemFocusChanged(Document, gained: value);
    }

    /// <summary>
    /// Gets the event loop of the browsing context group: each top-level browsing context creates its own event loop, and
    /// the nested browsing contexts share the event loop of their top-level browsing context. The tasks of the documents
    /// (e.g. the <c>load</c> events, the timers and the scripts) are queued in it.
    /// </summary>
    public DomEventLoop EventLoop { get; }

    internal void QueueTask(Action task) => EventLoop.QueueTask(task);

    /// <summary>
    /// Navigates the browsing context to <paramref name="url"/> (resolved against the URL of the active document). The
    /// document is created by a task of the <see cref="DomEventLoop"/>, from the resource returned by
    /// <see cref="BrowsingContextOptions.DocumentLoader"/>. A navigation to a fragment of the active document is synchronous.
    /// The other ones replace the ongoing navigation, also when it is a reload or a traversal of the session history.
    /// </summary>
    public void Navigate(string url) => NavigateFromBrowserUI(url);

    /// <summary>The steps of <see cref="Navigate(string)"/>, which return the identifier of the navigation that started (see <see cref="OngoingNavigationId"/>), or 0 when none started (e.g. a navigation to a fragment).</summary>
    internal int NavigateFromBrowserUI(string url)
    {
        ArgumentNullException.ThrowIfNull(url);
        var urlRecord = UrlParser.Parse(url, Document.DocumentBaseUrl, Document.Encoding) ?? throw new ArgumentException($"'{url}' is not a valid URL", nameof(url));
        return Navigate(urlRecord, sourceDocument: null, NavigationHistoryBehavior.Auto, userInvolvement: UserNavigationInvolvement.BrowserUI);
    }

    /// <summary>
    /// Navigates the browsing context to <c>about:blank</c>, and loads the HTML document returned by <paramref name="html"/>
    /// (see <see cref="Navigate(string, Func{Url, string})"/>).
    /// </summary>
    /// <param name="html">Returns the HTML content of the document, given its URL (<c>about:blank</c>).</param>
    /// <returns>The new active document.</returns>
    public Document Navigate(Func<Url, string> html) => Navigate(AboutBlank, html);

    /// <summary>
    /// Navigates the browsing context to <c>about:blank</c>, and loads the document returned by <paramref name="resource"/>
    /// (see <see cref="Navigate(string, Func{Url, DocumentResource})"/>).
    /// </summary>
    /// <param name="resource">Returns the resource of the document, given its URL (<c>about:blank</c>), or null for a network error.</param>
    /// <returns>The new active document.</returns>
    public Document Navigate(Func<Url, DocumentResource?> resource) => Navigate(AboutBlank, resource);

    /// <summary>
    /// Navigates the browsing context to <paramref name="url"/> (resolved against the URL of the active document), and
    /// loads the HTML document returned by <paramref name="html"/>. The document is created synchronously and becomes the
    /// active document: when the method returns, its <c>readyState</c> is <c>interactive</c>, and the
    /// <c>DOMContentLoaded</c> and <c>load</c> events are fired by the tasks of the <see cref="DomEventLoop"/> (see
    /// <see cref="DomEventLoop.RunUntilIdle"/>). <see cref="BrowsingContextOptions.DocumentLoader"/> is not used.
    /// </summary>
    /// <param name="url">The URL of the document, resolved against the URL of the active document.</param>
    /// <param name="html">Returns the HTML content of the document, given the resolved URL.</param>
    /// <returns>The new active document.</returns>
    /// <remarks>
    /// When a script engine runs a parser-blocking script that is not available yet (the
    /// <see cref="BrowsingContextOptions.DocumentLoader"/> completes asynchronously), the method returns once the parser
    /// pauses: the rest of the document is parsed by the tasks of the <see cref="DomEventLoop"/>, or use
    /// <see cref="NavigateAsync(string, Func{Url, string}, CancellationToken)"/>.
    /// </remarks>
    public Document Navigate(string url, Func<Url, string> html)
    {
        ArgumentNullException.ThrowIfNull(html);
        return Navigate(url, resolvedUrl => new DocumentResource(html(resolvedUrl) ?? throw new InvalidOperationException("The HTML content of the document is null")));
    }

    /// <summary>
    /// Navigates the browsing context to <paramref name="url"/> (resolved against the URL of the active document), and
    /// loads the document returned by <paramref name="resource"/>, as if it was returned by
    /// <see cref="BrowsingContextOptions.DocumentLoader"/>: HTML, XML or text, from its decoded content or its bytes (see
    /// <see cref="DocumentResource"/>). The document is created synchronously and becomes the active document (see
    /// <see cref="Navigate(string, Func{Url, string})"/>).
    /// </summary>
    /// <param name="url">The URL of the document, resolved against the URL of the active document.</param>
    /// <param name="resource">
    /// Returns the resource of the document, given the resolved URL. When it returns null, the document is an error document
    /// whose origin is opaque, as for a network error. A response whose status is 204 or 205, or whose
    /// <c>Content-Disposition</c> is <c>attachment</c>, does not create a document: the active document stays.
    /// </param>
    /// <returns>The new active document.</returns>
    public Document Navigate(string url, Func<Url, DocumentResource?> resource)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(resource);
        if (IsDestroyed)
            throw new InvalidOperationException("The browsing context is destroyed");

        var urlRecord = UrlParser.Parse(url, Document.DocumentBaseUrl, Document.Encoding) ?? throw new ArgumentException($"'{url}' is not a valid URL", nameof(url));
        if (urlRecord.Scheme == "javascript")
            throw new ArgumentException("A javascript: URL cannot be navigated to with a document", nameof(url));

        // https://wicg.github.io/scroll-to-text-fragment/#fragment-directive: the fragment directive is removed from the URL
        var fragmentDirective = AreTextDirectivesEnabled ? TextDirectives.RemoveFragmentDirective(urlRecord) : null;

        // The new navigation aborts the ongoing one. The history handling is the one of an "auto" navigation.
        var historyHandling = Document.IsInitialAboutBlank || UrlEquals(urlRecord, Document.UrlRecord, excludeFragments: false)
            ? NavigationHistoryBehavior.Replace
            : NavigationHistoryBehavior.Push;

        // The timing of the navigation: the resource is requested when the navigation starts
        var timing = new DocumentLoadTimingInfo { NavigationStart = EventLoop.TimeProvider.GetTimestamp() };
        var measure = WebPlatformTelemetry.StartNavigation(urlRecord, GetNavigationType(historyHandling, traversal: false), topLevel: Parent is null);
        timing.FetchStart = EventLoop.TimeProvider.GetTimestamp();
        DocumentResource? documentResource;
        try
        {
            documentResource = resource(new Url(urlRecord));
            if (IsDestroyed)
                throw new InvalidOperationException("The browsing context is destroyed");
        }
        catch
        {
            WebPlatformTelemetry.StopNavigation(measure, topLevel: Parent is null, WebPlatformTelemetry.NavigationOutcomeAborted);
            throw;
        }

        CancelOngoingNavigation();
        _navigationMeasure = measure;
        var parameters = new DocumentParameters
        {
            HistoryHandling = historyHandling,
            Timing = timing,

            // The application navigates the browsing context, as the user of a browser does with its user interface
            FragmentDirective = fragmentDirective,
            UserInvolvement = UserNavigationInvolvement.BrowserUI,
        };

        if (documentResource is null)
        {
            // A network error: an error document, whose origin is opaque
            documentResource = new DocumentResource("");
            parameters.OpaqueOrigin = true;
        }
        else if (HasNoDocument(documentResource))
        {
            EndNavigationTelemetry(WebPlatformTelemetry.NavigationOutcomeNoDocument);
            return Document;
        }
        else if (documentResource.Url is not null)
        {
            urlRecord = UrlParser.Parse(documentResource.Url, baseUrl: null) ?? urlRecord;
        }

        if (!parameters.OpaqueOrigin && !ApplyOpenerPolicy(urlRecord, parameters, documentResource.Headers))
        {
            // A network error: a sandboxed document cannot have an opener policy
            ResponseBodies.Discard(documentResource);
            documentResource = new DocumentResource("");
            parameters.OpaqueOrigin = true;
        }

        ApplyNavigationResponseClientHints(urlRecord, documentResource.Headers);

        // The document is parsed synchronously, as by the tasks of the networking task source of a browser
        using var task = EventLoop.EnterTask();
        return LoadDocument(urlRecord, parameters, documentResource);
    }

    /// <summary>
    /// Navigates the browsing context to <paramref name="url"/> and loads the HTML document returned by
    /// <paramref name="html"/> (see <see cref="Navigate(string, Func{Url, string})"/>), and waits until the parser has
    /// finished: while the parser waits for a script, the tasks of the <see cref="EventLoop"/> run.
    /// </summary>
    /// <param name="url">The URL of the document, resolved against the URL of the active document.</param>
    /// <param name="html">Returns the HTML content of the document, given the resolved URL.</param>
    /// <param name="cancellationToken">
    /// A token to stop the parser between two tokens of the markup or while it waits, and to stop the microtasks. It does not stop
    /// a running script. The context keeps the incomplete document, which is parsed by the next call that runs the
    /// <see cref="EventLoop"/>, or replaced by the next navigation. When the token is already canceled, the context does not navigate.
    /// </param>
    /// <returns>The new active document.</returns>
    /// <exception cref="OperationCanceledException">The token was canceled before the document was parsed.</exception>
    public Task<Document> NavigateAsync(string url, Func<Url, string> html, CancellationToken cancellationToken = default)
    {
        return NavigateAsync(static state => state.Context.Navigate(state.Url, state.Html), (Context: this, Url: url, Html: html), cancellationToken);
    }

    /// <summary>
    /// Navigates the browsing context to <paramref name="url"/> and loads the document returned by
    /// <paramref name="resource"/> (see <see cref="Navigate(string, Func{Url, DocumentResource})"/>), and waits until the
    /// parser has finished: while the parser waits for a script, the tasks of the <see cref="EventLoop"/> run.
    /// </summary>
    /// <param name="url">The URL of the document, resolved against the URL of the active document.</param>
    /// <param name="resource">Returns the resource of the document, given the resolved URL (null for a network error).</param>
    /// <param name="cancellationToken">
    /// A token to stop the parser between two tokens of the markup or while it waits, and to stop the microtasks. It does not stop
    /// a running script. The context keeps the incomplete document, which is parsed by the next call that runs the
    /// <see cref="EventLoop"/>, or replaced by the next navigation. When the token is already canceled, the context does not navigate.
    /// </param>
    /// <returns>The new active document.</returns>
    /// <exception cref="OperationCanceledException">The token was canceled before the document was parsed.</exception>
    public Task<Document> NavigateAsync(string url, Func<Url, DocumentResource?> resource, CancellationToken cancellationToken = default)
    {
        return NavigateAsync(static state => state.Context.Navigate(state.Url, state.Resource), (Context: this, Url: url, Resource: resource), cancellationToken);
    }

    /// <summary>
    /// Navigates the browsing context to <c>about:blank</c>, loads the HTML document returned by <paramref name="html"/>,
    /// and waits until the parser has finished (see <see cref="NavigateAsync(string, Func{Url, string}, CancellationToken)"/>).
    /// </summary>
    /// <param name="html">Returns the HTML content of the document, given its URL (<c>about:blank</c>).</param>
    /// <param name="cancellationToken">
    /// A token to stop the parser between two tokens of the markup or while it waits, and to stop the microtasks. It does not stop
    /// a running script. The context keeps the incomplete document, which is parsed by the next call that runs the
    /// <see cref="EventLoop"/>, or replaced by the next navigation. When the token is already canceled, the context does not navigate.
    /// </param>
    /// <returns>The new active document.</returns>
    /// <exception cref="OperationCanceledException">The token was canceled before the document was parsed.</exception>
    public Task<Document> NavigateAsync(Func<Url, string> html, CancellationToken cancellationToken = default) => NavigateAsync(AboutBlank, html, cancellationToken);

    /// <summary>
    /// Navigates the browsing context to <c>about:blank</c>, loads the document returned by <paramref name="resource"/>,
    /// and waits until the parser has finished (see <see cref="NavigateAsync(string, Func{Url, DocumentResource}, CancellationToken)"/>).
    /// </summary>
    /// <param name="resource">Returns the resource of the document, given its URL (<c>about:blank</c>), or null for a network error.</param>
    /// <param name="cancellationToken">
    /// A token to stop the parser between two tokens of the markup or while it waits, and to stop the microtasks. It does not stop
    /// a running script. The context keeps the incomplete document, which is parsed by the next call that runs the
    /// <see cref="EventLoop"/>, or replaced by the next navigation. When the token is already canceled, the context does not navigate.
    /// </param>
    /// <returns>The new active document.</returns>
    /// <exception cref="OperationCanceledException">The token was canceled before the document was parsed.</exception>
    public Task<Document> NavigateAsync(Func<Url, DocumentResource?> resource, CancellationToken cancellationToken = default) => NavigateAsync(AboutBlank, resource, cancellationToken);

    private Task<Document> NavigateAsync<TState>(Func<TState, Document> navigate, TState state, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled<Document>(cancellationToken);

        Document document;
        try
        {
            using var scope = EventLoop.EnterRun(cancellationToken);
            document = navigate(state);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<Document>(cancellationToken);
        }

        return WaitForParserAsync(document, cancellationToken);
    }

    private static async Task<Document> WaitForParserAsync(Document document, CancellationToken cancellationToken)
    {
        await HtmlDocumentParser.WaitForParserAsync(document, cancellationToken).ConfigureAwait(false);
        return document;
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/document-sequences.html#the-rules-for-choosing-a-navigable: returns the navigable
    /// that a hyperlink, a form or <c>window.open()</c> targeting <paramref name="name"/> navigates. For <c>_blank</c> and the
    /// names that are not found, a new auxiliary browsing context is created (with this browsing context as opener, unless
    /// <paramref name="noopener"/> is true). The initial about:blank document of a new one gets its origin, its base URL and
    /// its policies from <paramref name="creatorDocument"/> when it is given (e.g. the entry document of <c>window.open()</c>),
    /// else from the document of the opener.
    /// </summary>
    internal BrowsingContext? ChooseNavigable(string name, bool noopener, out WindowType windowType, Document? creatorDocument = null)
    {
        windowType = WindowType.ExistingOrNone;
        if (name.Length == 0 || Infra.InfraAscii.EqualsIgnoreAsciiCase(name, "_self"))
            return this;

        if (Infra.InfraAscii.EqualsIgnoreAsciiCase(name, "_parent"))
            return Parent ?? this;

        if (Infra.InfraAscii.EqualsIgnoreAsciiCase(name, "_top"))
            return Top;

        if (!Infra.InfraAscii.EqualsIgnoreAsciiCase(name, "_blank") && FindNavigableByName(name) is { } existing)
            return existing;

        if (IsDestroyed)
            return null;

        // A new top-level traversable is requested: a document sandboxed without allow-popups cannot create it
        var currentDocument = Document;
        if ((currentDocument.ActiveSandboxingFlags & SandboxingFlags.AuxiliaryNavigation) != SandboxingFlags.None)
            return null;

        // https://html.spec.whatwg.org/multipage/document-sequences.html#the-rules-for-choosing-a-navigable, step 8.2.1: a new
        // top-level traversable consumes the user activation of the window
        currentDocument.RelevantWindow?.ConsumeUserActivation();

        // In the presence of an opener policy, the nested documents that are cross-origin with their top-level document open
        // their popups without opener. The opener policy is the one of the top-level document: the nested documents have none.
        // The popups of the credentialless iframes have no opener (https://wicg.github.io/anonymous-iframe/#spec-window-open).
        if ((Top.Document.OpenerPolicy.Value is OpenerPolicyValue.SameOrigin or OpenerPolicyValue.SameOriginPlusCoep && !OriginRecord.IsSameOrigin(currentDocument.Origin, currentDocument.TopLevelOrigin))
            || currentDocument.IsCredentialless)
        {
            noopener = true;
            name = "_blank";
        }

        // A new top-level traversable, whose target name is the name (except _blank)
        windowType = noopener ? WindowType.NewWithNoOpener : WindowType.NewAndUnrestricted;
        var targetName = Infra.InfraAscii.EqualsIgnoreAsciiCase(name, "_blank") ? "" : name;
        // https://html.spec.whatwg.org/multipage/document-sequences.html#creating-a-new-auxiliary-browsing-context: the sandboxing
        // flags of the document propagate to the popup, unless it uses allow-popups-to-escape-sandbox
        var popupSandboxingFlags = (currentDocument.ActiveSandboxingFlags & SandboxingFlags.PropagatesToAuxiliaryBrowsingContexts) != SandboxingFlags.None ? currentDocument.ActiveSandboxingFlags : SandboxingFlags.None;
        var popup = CreateAuxiliaryBrowsingContext(targetName, noopener ? null : Document, popupSandboxingFlags, creator: this, creatorDocument);
        popup._isNewTopLevelTraversable = true;

        // The window of the new top-level browsing context is the active window of the user: it takes the system focus from
        // the window of the group that has it (from a task: the focus events are not fired while the script that opens it runs)
        popup._hasSystemFocus = false;
        popup.QueueTask(() =>
        {
            if (popup.GetGroupTopLevelBrowsingContexts().Any(static context => context._hasSystemFocus))
            {
                popup.SetSystemFocus(true);
            }
        });

        // https://html.spec.whatwg.org/multipage/document-sequences.html#the-rules-for-choosing-a-navigable, step 8.2.9: a
        // sandboxed document can navigate the popups it opens
        if ((currentDocument.ActiveSandboxingFlags & SandboxingFlags.Navigation) != SandboxingFlags.None)
        {
            popup.OnePermittedSandboxedNavigator = this;
        }

        return popup;
    }

    /// <summary>https://html.spec.whatwg.org/multipage/document-sequences.html#find-a-navigable-by-target-name</summary>
    private BrowsingContext? FindNavigableByName(string name)
    {
        // The subtrees to search are « traversable, this navigable » (the first implementation-defined choice, as Gecko and
        // Blink), searched in reverse order: the descendants of this navigable first, then the other navigables of its page
        if (Find(this, name) is { } result)
            return result;

        if (!ReferenceEquals(Top, this) && Find(Top, name) is { } inPage)
            return inPage;

        // The other top-level browsing contexts of the group, whose navigables this browsing context is familiar with and is
        // allowed by sandboxing to navigate: as in Blink, a sandboxed document finds only the popups it opened (it is their one
        // permitted sandboxed navigator), and a document sandboxed without allow-popups then gets no navigable
        var currentDocument = Document;
        var sandboxingFlags = currentDocument.ActiveSandboxingFlags;
        var hasTransientActivation = currentDocument.RelevantWindow?.HasTransientActivation ?? false;
        foreach (var topLevel in GetGroupTopLevelBrowsingContexts())
        {
            if (ReferenceEquals(topLevel, Top) || topLevel.IsDestroyed || topLevel.IsClosing || IsInOtherGroup(topLevel))
                continue;

            foreach (var navigable in topLevel.GetInclusiveDescendantNavigables())
            {
                if (navigable.Name == name && IsFamiliarWith(navigable) && Sandboxing.IsAllowedToNavigate(this, navigable, sandboxingFlags, hasTransientActivation))
                    return navigable;
            }
        }

        return null;

        static BrowsingContext? Find(BrowsingContext navigable, string name)
        {
            foreach (var candidate in navigable.GetInclusiveDescendantNavigables())
            {
                if (candidate.Name == name)
                    return candidate;
            }

            return null;
        }
    }

    /// <summary>https://html.spec.whatwg.org/multipage/document-sequences.html#familiar-with</summary>
    internal bool IsFamiliarWith(BrowsingContext other)
    {
        var origin = Document.Origin;
        if (OriginRecord.IsSameOrigin(origin, other.Document.Origin))
            return true;

        if (ReferenceEquals(Top, other))
            return true;

        if (other.Parent is null && other.IsAuxiliary && other.Opener is { IsDestroyed: false } opener && !ReferenceEquals(opener, other) && IsFamiliarWith(opener))
            return true;

        for (var ancestor = other.Parent; ancestor is not null; ancestor = ancestor.Parent)
        {
            if (OriginRecord.IsSameOrigin(origin, ancestor.Document.Origin))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Whether a document of <paramref name="sourceNavigable"/> can navigate this navigable, beyond the sandboxing flags.
    /// As in the browsers:
    /// <list type="bullet">
    /// <item>A document can navigate its top-level traversable only when it is same origin with the top-level document, or
    /// with transient activation (the framebusting intervention, WPT <c>cross-origin-top-navigation-without-user-activation.window.js</c>).
    /// A sandboxed document allowed to navigate it (<c>allow-top-navigation</c>) can when its parent can. As in Safari, the
    /// navigations to a URL that is same site with the top-level document are allowed (WPT <c>location-replace-cross-site.html</c>).</item>
    /// <item>A document can navigate another navigable that is not a top-level traversable, of its tree or of another tree
    /// (e.g. a frame of its opener or of a popup), only when it is same origin with the document of the navigable or of one
    /// of its ancestors (the "familiar with" relationship, WPT <c>child-navigates-parent-cross-origin.window.js</c>).</item>
    /// </list>
    /// The navigables it contains, and the top-level traversables of other trees (popups, openers), are not restricted here,
    /// as in Gecko.
    /// </summary>
    private bool IsAllowedToBeNavigatedBy(BrowsingContext sourceNavigable, Document sourceDocument, bool hasTransientActivation, UrlRecord url)
    {
        if (Parent is null && !ReferenceEquals(sourceNavigable.Top, Top))
            return true;

        for (BrowsingContext? current = this; current is not null; current = current.Parent)
        {
            if (ReferenceEquals(current, sourceNavigable))
                return true;
        }

        if (Parent is null)
            return hasTransientActivation || OriginRecord.IsSameSite(OriginRecord.FromUrl(url), Document.Origin) || IsFramebustingAllowed(sourceNavigable, sourceDocument, Document.Origin);

        for (BrowsingContext? current = this; current is not null; current = current.Parent)
        {
            if (OriginRecord.IsSameOrigin(sourceDocument.Origin, current.Document.Origin))
                return true;
        }

        return false;

        // As in Firefox: a document that is same origin with the top-level document, or a sandboxed document allowed to
        // navigate the top-level traversable (allow-top-navigation) whose parent can, can navigate it without activation
        static bool IsFramebustingAllowed(BrowsingContext navigable, Document document, OriginRecord topOrigin)
        {
            while (navigable.Parent is { } parent)
            {
                if (OriginRecord.IsSameOrigin(document.Origin, topOrigin))
                    return true;

                var flags = document.ActiveSandboxingFlags;
                if (flags == SandboxingFlags.None || (flags & SandboxingFlags.TopLevelNavigationWithoutUserActivation) != SandboxingFlags.None)
                    return false;

                navigable = parent;
                document = parent.Document;
            }

            return true;
        }
    }

    /// <summary>https://html.spec.whatwg.org/multipage/browsing-the-web.html#navigate</summary>
    /// <param name="url">The URL to navigate to.</param>
    /// <param name="sourceDocument">The document that initiates the navigation, whose URL is the referrer.</param>
    /// <param name="historyHandling">The history handling.</param>
    /// <param name="srcdoc">The content of the iframe srcdoc document, or null.</param>
    /// <param name="initialInsertion">Whether the navigation is the one of the insertion of an iframe.</param>
    /// <param name="referrerPolicy">The referrer policy of the request (e.g. the <c>referrerpolicy</c> attribute of the iframe), or the empty string.</param>
    /// <param name="postResource">The body of a POST request (the submission of a form), or null for a GET request.</param>
    /// <param name="traversalEntry">The session history entry whose document a history traversal (or a reload) loads again, or null.</param>
    /// <param name="exceptionsEnabled">Whether a navigation that the source document is not allowed to perform throws a "SecurityError" DOMException (e.g. a Location navigation).</param>
    /// <param name="hasTransientActivation">Whether the window of the source document has transient activation (the source snapshot params), or null to get it now. <c>window.open()</c> gets it before the creation of the popup consumes it.</param>
    /// <param name="navigationApiState">The navigation API state of the new entry (<c>navigation.navigate()</c>), or null.</param>
    /// <param name="apiMethodTracker">The navigation API method tracker of <c>navigation.navigate()</c>, or null.</param>
    /// <param name="userInvolvement">The user navigation involvement (e.g. a hyperlink activated by a trusted event).</param>
    /// <param name="sourceElement">The element responsible for the navigation (a hyperlink, a submit button or a form), or null.</param>
    /// <param name="formData">The entry list of the submitted form of a form submission (the navigate event gets the one of a POST navigation), or null.</param>
    /// <param name="response">The response of the navigation, already fetched by the container (the <c>embed</c> and <c>object</c> elements), or null to fetch it.</param>
    /// <param name="reloadKeepsReferrer">Whether a reload sends the referrer of the document state of the entry (true), or the one of the source document (false, the declarative refresh).</param>
    /// <param name="isContainerNavigation">Whether the container of the navigable navigates it to the URL of its attributes (see <see cref="DocumentState.IsContainerNavigation"/>).</param>
    /// <returns>
    /// The identifier of the navigation that started (see <see cref="OngoingNavigationId"/>), even when it ended or was replaced
    /// since (e.g. by a beforeunload event handler), or 0 when none started: a navigation to a fragment, or an ignored navigation.
    /// </returns>
    internal int Navigate(UrlRecord url, Document? sourceDocument, NavigationHistoryBehavior historyHandling, string? srcdoc = null, bool initialInsertion = false, string referrerPolicy = "", PostResource? postResource = null, SessionHistoryEntry? traversalEntry = null, bool exceptionsEnabled = false, bool? hasTransientActivation = null, NavigationApiStateValue? navigationApiState = null, NavigationApiMethodTracker? apiMethodTracker = null, UserNavigationInvolvement userInvolvement = UserNavigationInvolvement.None, Element? sourceElement = null, FormData? formData = null, DocumentResource? response = null, bool checkNavigationRateLimit = false, bool reloadKeepsReferrer = true, bool isContainerNavigation = false)
    {
        if (IsDestroyed)
            return 0;

        // https://html.spec.whatwg.org/multipage/system-state.html#protocol-handler-invocation: a registered handler of the
        // scheme handles the URL, so the navigation is a navigation to the URL of the handler. As in the browsers, the URL is
        // translated when the navigation starts, so the checks (the sandboxing, the beforeunload event...) run once, for the
        // URL that is navigated to.
        if (traversalEntry is null && url.Scheme is not ("http" or "https" or "file" or "about" or "blob" or "data" or "javascript") && Options.ProtocolHandlers?.Registry.Translate(url) is { } handlerUrl)
        {
            url = handlerUrl;
        }

        // As in the browsers, the navigables nested too deeply do not navigate (e.g. a document that loads itself in an
        // iframe with a relative URL would nest documents endlessly)
        if (GetNestingDepth() >= MaxNestingDepth && traversalEntry is null)
            return 0;

        if (traversalEntry is null && IsSelfReferentialNavigation(url, sourceDocument, postResource))
            return 0;

        // https://html.spec.whatwg.org/multipage/browsing-the-web.html#snapshotting-source-snapshot-params
        var sourceHasTransientActivation = hasTransientActivation ?? sourceDocument?.RelevantWindow?.HasTransientActivation ?? false;

        // https://html.spec.whatwg.org/multipage/browsing-the-web.html#navigate, step 5: the sandboxing flags of the source document
        if (traversalEntry is null && sourceDocument?.BrowsingContext is { } sourceNavigable
            && !Sandboxing.IsAllowedToNavigate(sourceNavigable, this, sourceDocument.ActiveSandboxingFlags, sourceHasTransientActivation))
        {
            if (exceptionsEnabled)
                throw new DomException("The document is not allowed to navigate this browsing context", "SecurityError");

            return 0;
        }

        if (traversalEntry is null && sourceDocument?.BrowsingContext is { } initiatorNavigable && !IsAllowedToBeNavigatedBy(initiatorNavigable, sourceDocument, sourceHasTransientActivation, url))
        {
            if (exceptionsEnabled)
                throw new DomException("The document is not allowed to navigate this browsing context", "SecurityError");

            return 0;
        }

        // As in the browsers, only a local file can navigate to a local file: the navigation from another document (of the web,
        // a data: URL, a sandboxed document...) is blocked before the navigate event is fired (the promises of
        // navigation.navigate() are rejected with an "AbortError" DOMException). A navigation without source document is
        // allowed only when the application starts it.
        if (traversalEntry is null && url.Scheme == "file" && (sourceDocument is null ? userInvolvement != UserNavigationInvolvement.BrowserUI : !IsLocalFileDocument(sourceDocument)))
        {
            // The navigation ends without document (e.g. the promise of WindowClient.navigate() is rejected)
            NavigationEndedWithoutDocument?.Invoke();
            return 0;
        }

        // https://wicg.github.io/scroll-to-text-fragment/#fragment-directive: the fragment directive (the part of the fragment
        // after ":~:") is removed from the URL; its text directives are searched in the document once it is navigated
        string? fragmentDirective = null;
        if (traversalEntry is null && AreTextDirectivesEnabled && TextDirectives.HasFragmentDirective(url))
        {
            url = url.Clone();
            fragmentDirective = TextDirectives.RemoveFragmentDirective(url);
        }

        var activeDocument = Document;

        // https://html.spec.whatwg.org/multipage/browsing-the-web.html#navigate, steps 11 to 13: a navigation (not a reload nor a
        // traversal) cancels the lazy loading of a lazy iframe container (e.g. a fragment navigation of its initial document)
        if (traversalEntry is null && activeDocument.UnloadCounter == 0 && Container is HtmlIFrameElement iframe && LazyLoading.WillLazyLoad(iframe))
        {
            LazyLoading.ClearResumptionSteps(iframe);
        }

        // https://html.spec.whatwg.org/multipage/browsing-the-web.html#navigate, step 14: the navigation is ignored when the
        // navigable is not allowed to perform a navigation (the rate limit), after the lazy loading of the container is canceled
        if (checkNavigationRateLimit && traversalEntry is null && !IsAllowedToPerformNavigationOrHistoryUpdate())
            return 0;

        // https://html.spec.whatwg.org/multipage/browsing-the-web.html#navigate-to-a-javascript:-url (ignored without a script engine)
        if (url.Scheme == "javascript")
        {
            if (Options.ScriptEngine is { } engine && Document.ScriptingEnabled)
            {
                var initiatorOrigin = sourceDocument is null ? null : Document.GetOriginDocument(sourceDocument);
                var generation = _javaScriptUrlNavigationGeneration;
                var isFormSubmission = formData is not null;

                // The location of the script that started the navigation, for the violations of the content security policies
                // (the navigation runs in a task)
                var scriptLocation = sourceDocument is { ContentSecurityPoliciesOrNull: not null, RelevantWindow.ScriptEngine: { } sourceEngine } ? sourceEngine.GetCurrentScriptLocation() : null;

                // https://html.spec.whatwg.org/multipage/browsing-the-web.html#navigate, steps 18 and 19: the navigation is the
                // ongoing navigation of the navigable, which a later navigation cancels, and a navigation of a child navigable
                // delays the load event of its parent. As in the browsers, a javascript: URL of a cross origin-domain document,
                // which does nothing, does not abort the ongoing navigation.
                var javaScriptNavigationId = 0;
                if (sourceDocument is null || Document.IsSameOriginDomain(sourceDocument, activeDocument))
                {
                    if (IsOnlyNavigableOfTraversal)
                    {
                        AbandonOngoingTraversal();
                    }

                    CancelOngoingNavigation();
                    javaScriptNavigationId = Interlocked.Increment(ref s_nextNavigationId);
                    _ongoingNavigation = javaScriptNavigationId;
                    _javaScriptUrlNavigationId = javaScriptNavigationId;
                    if (Parent is not null)
                    {
                        IsDelayingLoadEvents = true;
                    }
                }

                activeDocument.QueueGlobalTask(() =>
                {
                    // As in the browsers, a later javascript: URL navigation does not cancel this one: both scripts run (WPT
                    // url/javascript-urls.window.js); another navigation cancels it (WPT navigating-across-documents/007.html)
                    var supersededByJavaScriptUrl = false;
                    if (javaScriptNavigationId != 0 && _ongoingNavigation != javaScriptNavigationId)
                    {
                        if (!IsJavaScriptUrlNavigationOngoing || javaScriptNavigationId > _javaScriptUrlNavigationId)
                            return;

                        supersededByJavaScriptUrl = true;
                    }

                    if (generation != _javaScriptUrlNavigationGeneration)
                    {
                        if (javaScriptNavigationId != 0)
                        {
                            EndNavigationWithoutDocument();
                        }

                        return;
                    }

                    NavigateToJavaScriptUrl(engine, url, sourceDocument, initiatorOrigin, initialInsertion, sourceElement, scriptLocation, isFormSubmission, isOngoingNavigation: javaScriptNavigationId != 0 && !supersededByJavaScriptUrl, supersededByJavaScriptUrl);
                });
                return javaScriptNavigationId;
            }

            return 0;
        }

        if (historyHandling == NavigationHistoryBehavior.Auto)
        {
            // As in the browsers, a POST request to the URL of the document is not converted to a replace (the
            // specification converts every navigation to the URL of the document)
            historyHandling = postResource is null && UrlEquals(url, activeDocument.UrlRecord, excludeFragments: false) && (sourceDocument is null || Document.IsSameOrigin(sourceDocument, activeDocument))
                ? NavigationHistoryBehavior.Replace
                : NavigationHistoryBehavior.Push;
        }

        // The navigation must be a replace: the initial about:blank document, and the navigables of a prerendering
        // traversable, whose session history has a single entry (https://wicg.github.io/nav-speculation/prerendering.html#navigation-patches)
        if (activeDocument.IsInitialAboutBlank || Top.IsPrerendering)
        {
            historyHandling = NavigationHistoryBehavior.Replace;
        }

        if (srcdoc is null && postResource is null && traversalEntry is null && UrlEquals(url, ActiveEntry.Url, excludeFragments: true) && url.Fragment is not null)
        {
            NavigateToFragment(url, historyHandling, userInvolvement, sourceElement, navigationApiState, apiMethodTracker, fragmentDirective, sourceDocument?.Origin);
            return 0;
        }

        // https://html.spec.whatwg.org/multipage/browsing-the-web.html#navigate, step 21: a navigation is ignored while a traversal
        // (or a reload) is ongoing. As in the browsers, a navigation of the user (e.g. with the address bar) replaces it.
        if (_isTraversalOngoing && traversalEntry is null && userInvolvement != UserNavigationInvolvement.BrowserUI)
            return 0;

        // https://html.spec.whatwg.org/multipage/browsing-the-web.html#navigate, step 14: a navigation started by the
        // beforeunload, pagehide or unload event handlers of the document is ignored
        if (activeDocument.UnloadCounter > 0)
            return 0;

        // A new navigation, or a reload of the active entry
        if (traversalEntry is null || (ReferenceEquals(traversalEntry, ActiveEntry) && IsOnlyNavigableOfTraversal))
        {
            AbandonOngoingTraversal();
        }

        // The new navigation aborts the ongoing one (and the ongoing navigate event). The ongoing navigation of a traversal or
        // a reload is "traversal", set without informing the navigation API (the navigate event was fired by the traversal).
        CancelOngoingNavigation(informNavigationApi: traversalEntry is null);
        _isTraversalOngoing = traversalEntry is not null;
        var navigationId = Interlocked.Increment(ref s_nextNavigationId);
        _ongoingNavigation = navigationId;
        _ongoingNavigationSourceDocument = traversalEntry is null ? sourceDocument : null;
        StartNavigationTelemetry(url, historyHandling, traversal: traversalEntry is not null);
        if (_containerResourceTiming is { NavigationId: 0 } containerResourceTiming)
        {
            containerResourceTiming.NavigationId = navigationId;
        }

        // https://html.spec.whatwg.org/multipage/browsing-the-web.html#navigate, step 20: the navigate event of a navigation
        // initiated by a same origin-domain document, which can cancel or intercept it
        if (traversalEntry is null && userInvolvement != UserNavigationInvolvement.BrowserUI && sourceDocument is not null && Document.IsSameOriginDomain(activeDocument, sourceDocument)
            && !activeDocument.IsInitialAboutBlank && url.Scheme is "about" or "blob" or "data" or "file" or "http" or "https" && activeDocument.RelevantWindow is { } activeWindow)
        {
            var navigationType = historyHandling == NavigationHistoryBehavior.Push ? NavigationType.Push : NavigationType.Replace;
            if (!activeWindow.Navigation.FirePushReplaceReloadNavigateEvent(navigationType, url, isSameDocument: false, userInvolvement, sourceElement, postResource is null ? null : formData, navigationApiState?.Value, apiMethodTracker: apiMethodTracker))
                return navigationId;

            if (IsDestroyed || _ongoingNavigation != navigationId)
                return navigationId;
        }

        // https://html.spec.whatwg.org/multipage/browsing-the-web.html#checking-if-unloading-is-canceled: the beforeunload
        // event is fired at the documents that would be unloaded (synchronously, as the browsers do). The navigation is
        // canceled when the user does not confirm the unload prompt.
        if ((traversalEntry is null || !ReferenceEquals(_beforeUnloadFiredForEntry, traversalEntry)) && FireBeforeUnload())
        {
            if (_ongoingNavigation == navigationId)
            {
                EndNavigationWithoutDocument();
            }

            return navigationId;
        }

        if (IsDestroyed || _ongoingNavigation != navigationId)
            return navigationId;

        // https://html.spec.whatwg.org/multipage/browsing-the-web.html#navigate, step 22: a navigation of a child navigable
        // delays the load event of its parent; a reload or a traversal does not, except the restoration of the entry of a
        // child navigable inserted in a document loaded again by a traversal
        if (Parent is not null && (traversalEntry is null || initialInsertion))
        {
            IsDelayingLoadEvents = true;
        }

        // https://wicg.github.io/document-picture-in-picture/#close-on-navigation: the Picture-in-Picture window of the top-level
        // window is closed, and a Picture-in-Picture window that navigates to another document is closed instead
        if (DocumentPictureInPictureModel.OnNavigate(this))
        {
            if (_ongoingNavigation == navigationId)
            {
                EndNavigationWithoutDocument();
            }

            return navigationId;
        }

        // https://html.spec.whatwg.org/multipage/browsing-the-web.html#navigate, step 23.3: the active document stops loading
        if (traversalEntry is null)
        {
            activeDocument.QueueGlobalTask(() =>
            {
                if (_ongoingNavigation == navigationId && !IsDestroyed)
                {
                    Document.AbortDocumentAndDescendants(abortFetches: false);
                }
            });
        }

        // The blob URL entry is resolved when the URL is parsed (https://url.spec.whatwg.org/#concept-url-blob-entry): the
        // navigation loads the blob even if the URL is revoked before the document is loaded
        var blobUrlEntry = url.Scheme == "blob" ? BlobUrls.Resolve(url) : null;

        // https://fetch.spec.whatwg.org/#concept-scheme-fetch: the navigation of a child navigable obtains the blob in the
        // partition of its reserved environment (https://w3c.github.io/FileAPI/#check-for-same-partition-blob-url-usage); a
        // top-level navigation is not checked. A blob of another partition is a network error.
        if (blobUrlEntry is { Environment.Origin: { IsOpaque: false } blobOrigin } && Parent is not null)
        {
            var nonce = IsCredentiallessNavigable && Top.Window is { } topLevelWindow ? topLevelWindow.PageCredentiallessNonce : (Guid?)null;
            if (blobUrlEntry.StorageKey != StorageKey.Create(blobOrigin, nonce, this, isNavigable: true))
            {
                blobUrlEntry = null;
            }
        }

        // A traversal (e.g. a reload) uses the URL of the session history entry, whose blob URL entry was resolved when the
        // document was loaded: the document is loaded again even if the URL was revoked since
        if (blobUrlEntry is null && url.Scheme == "blob" && traversalEntry?.DocumentState.Document is { UrlBlobEntry: { } documentBlobUrlEntry } traversedDocument && traversedDocument.Url == url.Serialize())
        {
            blobUrlEntry = documentBlobUrlEntry;
        }

        // https://html.spec.whatwg.org/multipage/browsing-the-web.html#snapshotting-target-snapshot-params: the referrer policy
        // of the iframe, which masks the ancestor origins of the new document
        var iframeElementReferrerPolicy = GetIframeElementReferrerPolicy();

        // The sandboxing flags of the new document are the ones of the container when the navigation starts: a later
        // change of the sandbox attribute applies to the next navigation
        var targetSandboxingFlags = GetIframeSandboxingFlags();

        // https://w3c.github.io/webappsec-cspee/#html-integration: the required CSP of the target snapshot params (the csp
        // attribute of the iframe when the navigation starts)
        var requiredPolicy = GetRequiredContentSecurityPolicy();
        var navigationActivity = _navigationMeasure.Activity;
        QueueTask(() =>
        {
            if (_ongoingNavigation != navigationId || IsDestroyed)
                return;

            // The fetch of the navigation is part of its activity
            using var activityScope = WebPlatformTelemetry.EnterActivity(navigationActivity);
            StartLoadingDocument(navigationId, url, sourceDocument, sourceHasTransientActivation, historyHandling, srcdoc, referrerPolicy, iframeElementReferrerPolicy, targetSandboxingFlags, requiredPolicy, blobUrlEntry, postResource, traversalEntry, response, isFormSubmission: formData is not null, fragmentDirective, userInvolvement, reloadKeepsReferrer, isContainerNavigation);
        });
        return navigationId;
    }

    /// <summary>
    /// The entry of the cross-document traversal that already fired beforeunload at the documents of the navigable (before
    /// its navigate event, see <see cref="ApplyTraverseHistoryStep"/>), while the navigation that loads the entry starts: it
    /// does not fire the event again.
    /// </summary>
    private SessionHistoryEntry? _beforeUnloadFiredForEntry;

    /// <summary>
    /// The document that initiated the traversal that loads the document of an entry, whose navigational prefetches the
    /// navigation uses (https://html.spec.whatwg.org/multipage/nav-history-apis.html#delta-traverse: the document of the
    /// <c>History</c> object, which may be the document of another navigable), or null for the active document.
    /// </summary>
    private (SessionHistoryEntry Entry, Document Document)? _traversalPrefetchSource;

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/browsing-the-web.html#checking-if-unloading-is-canceled: fires beforeunload at
    /// the active documents of the navigable and of its descendant navigables
    /// (https://html.spec.whatwg.org/multipage/browsing-the-web.html#fire-beforeunload). When a document that has sticky
    /// activation cancels the event, the user is asked to confirm the unloading, once, with
    /// <see cref="BrowsingContextOptions.UserPromptHandler"/> (without handler, the unloading is never canceled).
    /// </summary>
    /// <returns>Whether the user canceled the unloading.</returns>
    private bool FireBeforeUnload()
    {
        // A document whose beforeunload, pagehide or unload event handlers are running does not get the event again. As in the
        // browsers, document.open() is ignored on all the documents while the event is fired at any of them (the unload counter).
        var documents = new List<(Document Document, Window Window)>();
        foreach (var navigable in GetDescendantNavigables().Prepend(this).ToList())
        {
            var document = navigable.Document;
            if (document.UnloadCounter > 0 || document.RelevantWindow is not { } window || !ReferenceEquals(window.Document, document))
                continue;

            documents.Add((document, window));
        }

        foreach (var (document, _) in documents)
        {
            document.UnloadCounter++;
        }

        try
        {
            return FireBeforeUnloadEvents(documents);
        }
        finally
        {
            foreach (var (document, _) in documents)
            {
                document.UnloadCounter--;
            }
        }
    }

    private bool FireBeforeUnloadEvents(List<(Document Document, Window Window)> documents)
    {
        var unloadPromptShown = false;
        foreach (var (document, window) in documents)
        {
            // The document is unloaded by a handler of the event of another document
            if (!ReferenceEquals(window.Document, document))
                continue;

            EventLoop.TerminationNestingLevel++;
            try
            {
                var beforeUnloadEvent = BeforeUnloadEvent.CreateUninitializedBeforeUnloadEvent();
                beforeUnloadEvent.InitEvent("beforeunload", bubbles: false, cancelable: true);
                window.FireEvent(beforeUnloadEvent);

                // "If unloadPromptShown is false, document's active sandboxing flag set does not have its sandboxed modals flag
                // set, document's relevant global object has sticky activation, and beforeunloadEvent's canceled flag is set or
                // its returnValue attribute is not the empty string, then [...] ask the user to confirm that they wish to unload
                // the document, and pause while waiting for the user's response"
                if (!unloadPromptShown && window.HasStickyActivation && (beforeUnloadEvent.DefaultPrevented || beforeUnloadEvent.ReturnValue.Length > 0)
                    && window.ShowUserPrompt(UserPromptType.BeforeUnload, message: "", defaultValue: "") is { } result)
                {
                    unloadPromptShown = true;
                    if (!result.Accepted)
                        return true;
                }
            }
            finally
            {
                EventLoop.TerminationNestingLevel--;
            }
        }

        return false;
    }

    // Incremented to cancel the pending javascript: URL navigations
    private int _javaScriptUrlNavigationGeneration;

    // The identifier of the last javascript: URL navigation (see IsJavaScriptUrlNavigationOngoing)
    private int _javaScriptUrlNavigationId;

    /// <summary>
    /// Whether the ongoing navigation is a javascript: URL navigation, whose script has not run yet: as in the browsers, a
    /// form submission planned before it still navigates the navigable (the script may not create a document).
    /// </summary>
    internal bool IsJavaScriptUrlNavigationOngoing => _ongoingNavigation != 0 && _ongoingNavigation == _javaScriptUrlNavigationId;

    // The source document of the ongoing navigation (null for a traversal or a reload): the client of its request
    private Document? _ongoingNavigationSourceDocument;

    /// <summary>
    /// Cancels the ongoing navigation when its request was made by a document whose fetches are canceled
    /// (https://html.spec.whatwg.org/multipage/document-lifecycle.html#abort-a-document: the fetches in the context of the
    /// document, e.g. the navigation of an iframe by its parent document stopped by <c>window.stop()</c>), as in Chrome.
    /// </summary>
    internal void CancelNavigationFetchedBy(Document document)
    {
        if (!IsCrossDocumentNavigationOngoing || !ReferenceEquals(_ongoingNavigationSourceDocument, document) || _isTraversalOngoing)
            return;

        StopOngoingNavigation();
    }

    /// <summary>
    /// Cancels the ongoing navigation, that no other navigation replaces: the active document stays, and the navigation no longer
    /// delays the load event of the parent document.
    /// </summary>
    internal void StopOngoingNavigation()
    {
        AbandonOngoingTraversal();
        CancelOngoingNavigation();
        EndNavigationWithoutDocument();
    }

    /// <summary>Whether the navigable is navigating to another document (the ongoing navigation is not a javascript: URL navigation).</summary>
    internal bool IsCrossDocumentNavigationOngoing => _ongoingNavigation != 0 && _ongoingNavigation != _javaScriptUrlNavigationId;

    /// <summary>
    /// Whether the text directives are enabled (<see cref="WebPlatformFeatures.TextDirectivesEnabled"/>): the fragment
    /// directive is then removed from the URLs the navigable is navigated to.
    /// </summary>
    private bool AreTextDirectivesEnabled => (Options.Features ?? WebPlatformFeatures.Default).TextDirectivesEnabled;

    /// <summary>
    /// Whether the top-level browsing context is the only one of its browsing context group
    /// (https://html.spec.whatwg.org/multipage/document-sequences.html#browsing-context-group-set): no other top-level browsing
    /// context has script access to its documents (e.g. a popup opened with <c>noopener</c>).
    /// </summary>
    internal bool IsAloneInItsGroup
    {
        get
        {
            foreach (var topLevel in GetGroupTopLevelBrowsingContexts())
            {
                if (!ReferenceEquals(topLevel, Top) && !topLevel.IsDestroyed && !IsInOtherGroup(topLevel))
                    return false;
            }

            return true;
        }
    }

    /// <summary>
    /// Cancels the javascript: URL navigations of the navigable that are queued or running: as in the browsers (unspecified), a form
    /// submission planned to navigate the navigable takes precedence over them, so that the navigable does not load two documents.
    /// </summary>
    internal void CancelPendingJavaScriptUrlNavigations() => _javaScriptUrlNavigationGeneration++;

    /// <summary>https://html.spec.whatwg.org/multipage/browsing-the-web.html#navigate-to-a-javascript:-url</summary>
    private void NavigateToJavaScriptUrl(Scripting.ScriptEngine engine, UrlRecord url, Document? sourceDocument, Document? initiatorOrigin, bool initialInsertion, Element? sourceElement, Scripting.ScriptLocation? scriptLocation, bool isFormSubmission, bool isOngoingNavigation, bool supersededByJavaScriptUrl = false)
    {
        if (IsDestroyed)
            return;

        // The ongoing navigation is set to null. The canceled navigation no longer delays the load event of the parent document
        // (e.g. when the javascript: URL is blocked, or evaluates to a value that is not a string).
        if (isOngoingNavigation)
        {
            StopOngoingNavigation();
        }

        // The navigation of a cross origin-domain document is not the ongoing navigation: it is canceled after the origin
        // check (the browsers do not abort a navigation of a document because a cross-origin document tried to run a
        // javascript: URL in it)
        var document = Document;
        if (sourceDocument is not null && !Document.IsSameOriginDomain(sourceDocument, document))
            return;

        // As in the browsers (the specification only checks the target), a document sandboxed without allow-scripts cannot
        // run a script through a javascript: URL in another navigable (e.g. in a popup that escapes its sandbox)
        if (sourceDocument is not null && (sourceDocument.ActiveSandboxingFlags & SandboxingFlags.Scripts) != SandboxingFlags.None)
            return;

        // A navigation superseded by a later javascript: URL navigation leaves the ongoing navigation to it
        if (!isOngoingNavigation && !supersededByJavaScriptUrl)
        {
            StopOngoingNavigation();
        }

        // https://w3c.github.io/webappsec-csp/#should-block-navigation-request: the pre-navigation checks (the Trusted Types
        // default policy may convert the script, and the form-action directive of a form submission), then the inline checks of
        // the script directives, with the policies of the source of the navigation. The violation of an inline check is fired
        // at the element that started the navigation (a hyperlink, or the navigable container), as in the browsers.
        var urlString = url.Serialize();
        var policyDocument = sourceDocument ?? document;
        var violationElement = sourceElement is not null && ReferenceEquals(sourceElement.NodeDocument, policyDocument) ? sourceElement
            : Container is { } violationContainer && ReferenceEquals(violationContainer.NodeDocument, policyDocument) ? violationContainer
            : null;
        if (ContentSecurityPolicy.ShouldBlockJavaScriptUrlNavigation(policyDocument, ref urlString, isFormSubmission, violationElement, scriptLocation))
            return;

        if (!ReferenceEquals(policyDocument, document) && ContentSecurityPolicy.ShouldBlockJavaScriptUrlInTarget(document, urlString))
            return;

        var encodedScriptSource = urlString["javascript:".Length..];
        if (IsDestroyed || !ReferenceEquals(Document, document))
            return;

        // https://html.spec.whatwg.org/multipage/browsing-the-web.html#evaluate-a-javascript:-url
        var scriptSource = WebEncodingRegistry.CreateDecoder(WebEncodingId.Utf8).DecodeToString(PercentEncoding.PercentDecode(encodedScriptSource));
        var window = document.RelevantWindow!;
        var script = new Scripting.ClassicScript(window, scriptSource, document.BaseUri) { Url = document.Url };
        var generation = _javaScriptUrlNavigationGeneration;
        var ongoingNavigationBeforeScript = _ongoingNavigation;
        var result = Scripting.ScriptExecution.RunClassicScript(engine, script) as string;

        // As in the browsers, a form submission planned by the script (e.g. form.submit() in the iframe) takes precedence over the result
        if (generation != _javaScriptUrlNavigationGeneration)
            return;

        if (result is null)
        {
            // The load event of an iframe inserted with a javascript: URL is fired even when no document is created
            if (initialInsertion && !IsDestroyed && Document.IsInitialAboutBlank && Container is { } container)
            {
                if (container is HtmlIFrameElement iframe)
                {
                    iframe.RunIframeLoadEventSteps();
                }
                else
                {
                    container.FireEvent(new Event("load"));
                }
            }

            return;
        }

        if (IsDestroyed || !ReferenceEquals(Document, document))
            return;

        // As in the browsers, the result does not replace the document when the script started a navigation of the navigable
        // (e.g. javascript:location.href='...', whose result is the URL): the navigation continues. The specification creates
        // the document of the result, which the navigation replaces once its response arrives (https://github.com/whatwg/html/issues/3730).
        if (_ongoingNavigation != ongoingNavigationBeforeScript && IsCrossDocumentNavigationOngoing)
            return;

        // The result is the body of an HTML response, whose URL is the URL of the active document and whose origin is the origin of the initiator
        var parameters = new DocumentParameters
        {
            HistoryHandling = NavigationHistoryBehavior.Replace,

            // The navigation params have no request (https://html.spec.whatwg.org/multipage/browsing-the-web.html#evaluate-a-javascript:-url
            // questions the resulting null referrer): as in Chrome and Safari, the document keeps the referrer of the previous document
            Referrer = document.Referrer,
            ReferrerPolicy = document.ReferrerPolicy,
            OriginDocument = initiatorOrigin ?? Document.GetOriginDocument(document),

            // https://html.spec.whatwg.org/multipage/browsing-the-web.html#navigate-to-a-javascript:-url: the initiator origin
            // of the document state of the new entry
            InitiatorOrigin = sourceDocument?.Origin,
            IsContainerNavigation = ActiveEntry.DocumentState.IsContainerNavigation,
            AboutBaseUrl = document.AboutBaseUrl,
            OpenerPolicy = document.OpenerPolicy,
            OpenerPolicyReportingDocument = document.OpenerPolicyReportingDocument,
            EmbedderPolicy = document.EmbedderPolicy,
            DocumentIsolationPolicy = document.DocumentIsolationPolicy,

            // https://html.spec.whatwg.org/multipage/browsing-the-web.html#evaluate-a-javascript:-url: the policy container of
            // the active document
            PolicyContainer = PolicyContainer.Clone(document),
        };

        // The body of the response is the UTF-8 encoding of the result: its lone surrogates become U+FFFD
        LoadDocument(document.UrlRecord, parameters, DocumentResource.Create(Infra.InfraString.ToScalarValueString(result), "text/html;charset=utf-8"));
    }

    /// <summary>
    /// The destination of the request of a navigation (https://html.spec.whatwg.org/multipage/browsing-the-web.html#create-navigation-params-by-fetching,
    /// step 3): the element of the container of a nested browsing context, else <c>document</c>.
    /// </summary>
    private RequestDestination GetNavigationDestination() => Container?.LocalName switch
    {
        "iframe" => RequestDestination.Iframe,
        "frame" => RequestDestination.Frame,
        "embed" => RequestDestination.Embed,
        "object" => RequestDestination.Object,
        _ => RequestDestination.Document,
    };

    /// <summary>
    /// Aborts the ongoing navigation: its document is not loaded, and the <see cref="DocumentLoader.LoadAsync"/> call is canceled.
    /// The navigation API is informed about it (https://html.spec.whatwg.org/multipage/browsing-the-web.html#set-the-ongoing-navigation),
    /// except by a traversal, which sets the ongoing navigation directly.
    /// </summary>
    internal void CancelOngoingNavigation(bool informNavigationApi = true)
    {
        if (informNavigationApi && Document?.RelevantWindow?.NavigationIfCreated is { } navigation)
        {
            navigation.InformAboutAbortingNavigation();
        }

        _ongoingNavigation = 0;
        _ongoingNavigationSourceDocument = null;
        _isTraversalOngoing = false;
        EndNavigationTelemetry(WebPlatformTelemetry.NavigationOutcomeAborted);
        if (_loaderCancellation is { } cancellation)
        {
            _loaderCancellation = null;
            cancellation.Cancel();
        }
    }

    /// <summary>
    /// Creates the navigation params (https://html.spec.whatwg.org/multipage/browsing-the-web.html#populating-a-session-history-entry):
    /// the srcdoc and about:blank documents are created immediately, the other documents are provided by
    /// <see cref="BrowsingContextOptions.DocumentLoader"/>, possibly asynchronously.
    /// </summary>
    private void StartLoadingDocument(int navigationId, UrlRecord url, Document? sourceDocument, bool sourceHasTransientActivation, NavigationHistoryBehavior historyHandling, string? srcdoc, string referrerPolicy, string iframeElementReferrerPolicy, SandboxingFlags targetSandboxingFlags, string? requiredPolicy, FileApi.BlobUrlEntry? blobUrlEntry, PostResource? postResource, SessionHistoryEntry? traversalEntry, DocumentResource? fetchedResponse, bool isFormSubmission, string? fragmentDirective = null, UserNavigationInvolvement userInvolvement = UserNavigationInvolvement.None, bool reloadKeepsReferrer = true, bool isContainerNavigation = false)
    {
        var initiatorOrigin = sourceDocument is null ? null : Document.GetOriginDocument(sourceDocument);

        // A traversal to an about: document gives it the initiator origin of its document state, not the origin of the active document
        if (traversalEntry?.DocumentState is { HasInitiatorOrigin: true } storedState && url.Scheme == "about")
        {
            initiatorOrigin = storedState.InitiatorOriginDocument;
        }

        // https://html.spec.whatwg.org/multipage/browsing-the-web.html#navigate: "If sourceDocument is navigable's container
        // document, then reserve deferred fetch quota for navigable's container given url's origin"
        // (https://fetch.spec.whatwg.org/#reserve-deferred-fetch-quota). As in Chromium (the only implementation, and the
        // web-platform-tests), the origin of the document of a sandboxed iframe (without allow-same-origin) is opaque: the
        // iframe is cross-origin, and gets the minimal quota.
        if (traversalEntry is null && Container is { } navigableContainer && sourceDocument is not null && ReferenceEquals(sourceDocument, navigableContainer.NodeDocument))
        {
            var sandboxed = (GetIframeSandboxingFlags() & SandboxingFlags.Origin) != SandboxingFlags.None;
            DeferredFetch.ReserveQuota(navigableContainer, sandboxed ? OriginRecord.CreateOpaque() : OriginRecord.FromUrl(url));
        }

        // https://wicg.github.io/scroll-to-text-fragment/#restricting-the-text-fragment: the text directive user activation of
        // the active document is transferred to the request (a client-side redirect of a navigation the user is involved in).
        // As in the browsers, a navigation started by a script while its window has transient activation (e.g. window.open()
        // in a click event handler) has it too.
        var textDirectiveUserActivation = traversalEntry is null && (Document.TextDirectiveUserActivation || sourceHasTransientActivation);
        Document.TextDirectiveUserActivation = false;

        // https://w3c.github.io/webappsec-referrer-policy/#determine-requests-referrer: the referrer of the request is "client"
        referrerPolicy = ReferrerPolicies.GetRequestPolicy(referrerPolicy, sourceDocument);
        var referrer = sourceDocument is null ? null : ReferrerPolicies.DetermineReferrer(sourceDocument, url, referrerPolicy);

        // https://html.spec.whatwg.org/multipage/browsing-the-web.html#create-navigation-params-by-fetching: a traversal or a
        // reload that fetches a document again uses the referrer and the referrer policy of its document state (the ones of
        // the request that first fetched the document), not the URL and the policy of the active document that initiates it,
        // so a reloaded document keeps its referrer. A traversal also uses the initiator origin of the document state; as in
        // the browsers, a reload is initiated by the document it reloads (its SameSite=Strict cookies are sent, WPT
        // cookies/samesite/*-reload.https.html).
        OriginRecord? storedInitiatorOrigin = null;
        var usesStoredReferrer = false;
        if (traversalEntry?.DocumentState is { } documentState && url.Scheme is "http" or "https")
        {
            if (ReferenceEquals(traversalEntry, ActiveEntry))
            {
                usesStoredReferrer = reloadKeepsReferrer;
            }
            else if (documentState.RequestInitiatorOrigin is { } initiatorOfDocumentState)
            {
                usesStoredReferrer = true;
                storedInitiatorOrigin = initiatorOfDocumentState;
            }

            if (usesStoredReferrer)
            {
                referrer = documentState.RequestReferrer;
                referrerPolicy = documentState.RequestReferrerPolicy;
            }
        }

        var navigationStart = EventLoop.TimeProvider.GetTimestamp();
        var parameters = new DocumentParameters
        {
            HistoryHandling = historyHandling,
            Referrer = referrer ?? "",
            RequestReferrerPolicy = referrerPolicy,
            TraversalEntry = traversalEntry,
            IsContainerNavigation = traversalEntry?.DocumentState.IsContainerNavigation ?? isContainerNavigation,
            IframeElementReferrerPolicy = iframeElementReferrerPolicy,
            TargetSandboxingFlags = targetSandboxingFlags,
            SourceAllowsDownloading = sourceDocument is null || (sourceDocument.ActiveSandboxingFlags & SandboxingFlags.Downloads) == SandboxingFlags.None,
            FragmentDirective = fragmentDirective,
            UserInvolvement = userInvolvement,
            InitiatorOrigin = storedInitiatorOrigin ?? sourceDocument?.Origin,
            InitiatorTopLevelOrigin = sourceDocument?.TopLevelOrigin,
            SourceDocument = sourceDocument,

            // https://privacycg.github.io/storage-access/#navigation: the storage access of the active document of the
            // navigable, when it initiates the navigation (the environment id of the source snapshot params)
            // As in the browsers (https://github.com/privacycg/storage-access/issues/197), the document keeps its storage access when a
            // same-site document navigates it.
            SourceHasStorageAccess = Document.EnvironmentHasStorageAccess && sourceDocument is not null && (ReferenceEquals(sourceDocument, Document) || OriginRecord.IsSameSite(sourceDocument.Origin, Document.Origin)),
            StorageAccessOrigin = Document.Origin,
            TextDirectiveUserActivation = textDirectiveUserActivation,
            IsPostNavigation = postResource is not null,
            PostResource = postResource,
            Timing = new DocumentLoadTimingInfo
            {
                NavigationStart = navigationStart,
                FetchStart = navigationStart,
                Type = traversalEntry is null ? NavigationTimingType.Navigate : ReferenceEquals(traversalEntry, ActiveEntry) ? NavigationTimingType.Reload : NavigationTimingType.BackForward,
            },
        };

        // https://html.spec.whatwg.org/multipage/browsing-the-web.html#determining-navigation-params-policy-container: the
        // documents of the local schemes get a clone of the policy container stored in the session history entry, else of
        // the one of their initiator (the parent for a srcdoc document)
        var historyPolicyContainer = traversalEntry?.DocumentState.HistoryPolicyContainer;

        // A document of a local scheme loaded again from the session history keeps the required CSP it enforced (as in
        // Chromium): it is in its history policy container, or in the document state of a blob: document. A later change
        // of the csp attribute applies to the documents that are fetched again.
        if (traversalEntry is not null && url.Scheme is "about" or "blob" or "data")
        {
            requiredPolicy = historyPolicyContainer is null ? traversalEntry.DocumentState.HistoryRequiredContentSecurityPolicy : null;
        }

        parameters.RequiredContentSecurityPolicy = requiredPolicy;
        parameters.RequiredDocumentPolicy = GetRequiredDocumentPolicy();
        parameters.RequiredConnectionAllowlist = GetRequiredConnectionAllowlist();

        DocumentResource resource;
        if (srcdoc is null && IsNavigationRequestBlockedByContentSecurityPolicy(url, sourceDocument, isFormSubmission))
        {
            // https://html.spec.whatwg.org/multipage/browsing-the-web.html#create-navigation-params-by-fetching: a navigation
            // blocked by a content security policy is a network error (an error document, whose origin is opaque)
            resource = new DocumentResource("");
            parameters.OpaqueOrigin = true;
        }
        else if (srcdoc is not null)
        {
            // https://html.spec.whatwg.org/multipage/browsing-the-web.html#create-navigation-params-from-a-srcdoc-resource: the
            // URL is about:srcdoc; a traversal keeps the fragment of the entry (e.g. about:srcdoc#yo)
            url = traversalEntry is not null && MatchesAboutSrcdoc(url) ? url : AboutSrcdocUrl;
            parameters.PolicyContainer = historyPolicyContainer ?? (Container?.NodeDocument is { } parentDocument ? PolicyContainer.Clone(parentDocument) : PolicyContainer.Empty);
            resource = new DocumentResource(srcdoc);
            parameters.Srcdoc = srcdoc;
            parameters.Referrer = sourceDocument?.Url ?? "";
            parameters.ReferrerPolicy = historyPolicyContainer?.ReferrerPolicy ?? sourceDocument?.ReferrerPolicy ?? "";
            parameters.OriginDocument = initiatorOrigin;
            parameters.OpaqueOrigin = initiatorOrigin is null;
            parameters.AboutBaseUrl = traversalEntry?.DocumentState.AboutBaseUrl ?? sourceDocument?.DocumentBaseUrl;
            parameters.EmbedderPolicy = Container?.NodeDocument.EmbedderPolicy;
            parameters.DocumentIsolationPolicy = Container?.NodeDocument.DocumentIsolationPolicy ?? EmbedderPolicyValue.UnsafeNone;
        }
        else if (url.Scheme == "about")
        {
            // about:blank documents have the origin of the initiator; the other about: URLs are network errors
            resource = new DocumentResource("");
            parameters.ReferrerPolicy = historyPolicyContainer?.ReferrerPolicy ?? sourceDocument?.ReferrerPolicy ?? "";
            parameters.PolicyContainer = historyPolicyContainer ?? PolicyContainer.CloneOrNull(sourceDocument) ?? PolicyContainer.Empty;
            // (as in the browsers, "about:" alone is a blank document too)
            var inheritsOrigin = MatchesAboutBlank(url) || url.OpaquePath is "";
            parameters.OriginDocument = inheritsOrigin ? initiatorOrigin : null;
            parameters.OpaqueOrigin = initiatorOrigin is null || !inheritsOrigin;

            // A traversal gives to the document the values of its document state: the source document is the active document,
            // which did not create the document
            parameters.AboutBaseUrl = traversalEntry is null ? sourceDocument?.DocumentBaseUrl : traversalEntry.DocumentState.AboutBaseUrl;
            SetEmbedderPolicies(parameters, historyPolicyContainer, sourceDocument);

            if (MatchesAboutBlank(url))
            {
                InheritOpenerPolicy(sourceDocument, traversalEntry, parameters);
            }
        }
        else if (url.Scheme == "blob")
        {
            // https://fetch.spec.whatwg.org/#scheme-fetch: the content of the blob, whose type is the Content-Type
            if (blobUrlEntry is { } entry)
            {
                resource = new DocumentResource(entry.Object.Data) { Headers = [new("Content-Type", entry.Object.Type)] };
                parameters.BlobUrlEntry = entry;

                // The policy container of the initiator, else of the environment that created the blob URL
                // (https://html.spec.whatwg.org/multipage/browsers.html#creating-a-policy-container-from-a-fetch-response).
                // The policy container of a blob: URL is not stored in the session history: as in the browsers, a traversal
                // gets the one of the environment that created the blob URL, not the one of the active document.
                parameters.PolicyContainer = (traversalEntry is null ? PolicyContainer.CloneOrNull(sourceDocument) : null) ?? PolicyContainer.Clone(entry.Environment);
                SetEmbedderPolicies(parameters, traversalEntry is null ? null : parameters.PolicyContainer, sourceDocument);
                if (traversalEntry is not null || (sourceDocument is not null && OriginRecord.IsSameOrigin(OriginRecord.FromUrl(url), sourceDocument.Origin)))
                {
                    InheritOpenerPolicy(sourceDocument, traversalEntry, parameters);
                }
            }
            else
            {
                resource = new DocumentResource("");
                parameters.OpaqueOrigin = true;
            }
        }
        else if (url.Scheme == "data")
        {
            // https://fetch.spec.whatwg.org/#scheme-fetch: the body of the data: URL, whose type is the Content-Type. The
            // origin of the document is opaque.
            resource = Urls.DataUrl.Process(url) is var (mimeType, body) ? DocumentResource.Create(body, mimeType) : new DocumentResource("");
            parameters.PolicyContainer = historyPolicyContainer ?? PolicyContainer.CloneOrNull(sourceDocument) ?? PolicyContainer.Empty;
            parameters.OpaqueOrigin = true;
            SetEmbedderPolicies(parameters, historyPolicyContainer, sourceDocument);
        }
        else if (url.Scheme is not ("http" or "https" or "file"))
        {
            // https://html.spec.whatwg.org/multipage/browsing-the-web.html#attempt-to-create-a-non-fetch-scheme-document:
            // the URLs of the schemes that are not fetch schemes (e.g. mailto:, or an unknown scheme) are handed off to
            // external software: the navigation ends, and the active document stays
            EndNavigationWithoutDocument();
            return;
        }
        else if (fetchedResponse is not null)
        {
            // The response fetched by the container is processed as the response of the loader
            QueueTask(() => ProcessResponse(navigationId, url, parameters, fetchedResponse));
            return;
        }
        else if (Options.DocumentLoader is not null)
        {
            // https://wicg.github.io/nav-speculation/prerendering.html#navigate-activation: the navigation activates the
            // document that was prerendered for its URL
            if (TryActivatePrerender(url, sourceDocument, historyHandling, postResource, traversalEntry, parameters))
                return;

            // https://html.spec.whatwg.org/multipage/browsing-the-web.html#create-navigation-params-by-fetching: a request
            // whose redirect mode is "manual", whose redirects are followed by the navigation. Its cookies are the ones of
            // the navigable; the site for cookies of a nested navigation is the one of its container document
            // (https://httpwg.org/http-extensions/draft-ietf-httpbis-rfc6265bis.html#name-document-based-requests). The
            // navigation is initiated with a user activation when the window of the initiator has transient activation
            // (the "activation" user involvement of https://html.spec.whatwg.org/multipage/browsing-the-web.html#navigate).
            var cancellation = new CancellationTokenSource();
            _loaderCancellation = cancellation;
            var request = new FetchRequest(url)
            {
                Method = postResource is null ? "GET" : "POST",
                Body = postResource?.Body,
                Client = sourceDocument,
                Navigable = this,
                Origin = storedInitiatorOrigin?.Serialize() ?? sourceDocument?.SerializeOrigin() ?? "null",
                Referrer = !usesStoredReferrer ? "client" : referrer is { Length: > 0 } ? referrer : "no-referrer",
                ReferrerPolicy = referrerPolicy,
                Destination = GetNavigationDestination(),
                Mode = RequestMode.Navigate,
                CredentialsMode = FetchCredentialsMode.Include,
                UseUrlCredentials = true,
                RedirectMode = FetchRedirectMode.Manual,
                UserActivation = sourceHasTransientActivation,
                IsFormSubmission = isFormSubmission,
                CookieContext = new FetchCookieContext(GetCookieJar(IsCredentiallessNavigable), Parent?.Document.SiteForCookies, Parent?.Document.TopLevelOriginForCookies),

                // https://html.spec.whatwg.org/multipage/browsing-the-web.html#create-navigation-params-by-fetching: the reserved
                // environment of the new document, which a service worker may control
                ReservedClient = CreateReservedClient(url),
                ReplacesClientId = Document.IsInitialAboutBlank ? null : Document.EnvironmentId,
                // A reload loads the active entry again (https://fetch.spec.whatwg.org/#concept-request-reload-navigation-flag),
                // a traversal another entry of the session history
                IsReloadNavigation = traversalEntry is not null && ReferenceEquals(traversalEntry, ActiveEntry),
                IsHistoryNavigation = traversalEntry is not null && !ReferenceEquals(traversalEntry, ActiveEntry),

                // As in the browsers, a reload validates the document with the server (the cache mode of the request that a
                // service worker gets is "no-cache")
                CacheMode = traversalEntry is not null && ReferenceEquals(traversalEntry, ActiveEntry) ? "no-cache" : "default",
            };
            PrepareRequestOfPrerenderingNavigable(request);

            // https://html.spec.whatwg.org/multipage/browsing-the-web.html#create-navigation-params-by-fetching: the early hints
            // of the response (only the navigations of the top-level browsing contexts process them, as in the browsers)
            if (Parent is null)
            {
                request.ProcessEarlyHintsResponse = headers => ProcessEarlyHints(navigationId, request, parameters, headers);
            }

            parameters.ReservedClient = request.ReservedClient;
            parameters.Timing.FetchStart = EventLoop.TimeProvider.GetTimestamp();
            if (_containerResourceTiming is { } containerResourceTiming && containerResourceTiming.NavigationId == navigationId)
            {
                containerResourceTiming.Request = request;
            }

            if (postResource is not null)
            {
                request.HeaderList.Add(new("Content-Type", postResource.ContentType));
            }

            // https://w3c.github.io/webappsec-cspee/#abstract-opdef-set-the-sec-required-csp-header
            if (requiredPolicy is not null)
            {
                request.HeaderList.Add(new("Sec-Required-CSP", requiredPolicy));
            }

            // https://w3c.github.io/connection-allowlists/#sec-required-connection-allowlist
            if (parameters.RequiredConnectionAllowlist is { } requiredConnectionAllowlist)
            {
                request.HeaderList.Add(new("Sec-Required-Connection-Allowlist", requiredConnectionAllowlist));
            }

            // https://wicg.github.io/document-policy/#algo-set-sec-required-document-policy-header
            if (!parameters.RequiredDocumentPolicy.IsEmpty)
            {
                request.HeaderList.Add(new("Sec-Required-Document-Policy", parameters.RequiredDocumentPolicy.Serialize()));
            }

            // https://wicg.github.io/nav-speculation/prefetch.html#wait-for-a-matching-prefetch-record: the navigation uses the
            // response of a navigational prefetch of the source document, or waits for the one that is ongoing
            var prefetchSourceDocument = traversalEntry is not null && _traversalPrefetchSource is { } traversalSource && ReferenceEquals(traversalSource.Entry, traversalEntry) ? traversalSource.Document : sourceDocument;
            _traversalPrefetchSource = null;
            if (TryUsePrefetchRecord(navigationId, url, prefetchSourceDocument, postResource, parameters, StartNavigationFetch, cancellation.Token))
                return;

            // The response is processed by a task, even when the fetch completes synchronously: as with a network response,
            // the tasks already queued (e.g. a traversal, another navigation) run before
            StartNavigationFetch();
            return;

            void StartNavigationFetch() => Fetching.WhenCompleted(Fetching.StartFetch(request, cancellation.Token), response => ProcessNavigationResponse(navigationId, url, request, parameters, response, cancellation.Token), QueueTask);
        }
        else
        {
            // Nothing can be fetched: a network error
            resource = new DocumentResource("");
            parameters.OpaqueOrigin = true;
        }

        _ongoingNavigation = 0;
        if (srcdoc is null && !ApplyOpenerPolicy(url, parameters, resource.Headers))
        {
            resource = new DocumentResource("");
            parameters.OpaqueOrigin = true;
        }

        LoadDocument(url, parameters, resource);
    }

    /// <summary>
    /// The processEarlyHintsResponse steps of the fetch of a navigation (https://html.spec.whatwg.org/multipage/browsing-the-web.html#create-navigation-params-by-fetching):
    /// the first early hints response starts its preloads (see <see cref="EarlyHintPreloads"/>), which the document commits;
    /// the next ones are ignored, unless the navigation was redirected to another origin since.
    /// </summary>
    private void ProcessEarlyHints(int navigationId, FetchRequest request, DocumentParameters parameters, IReadOnlyList<KeyValuePair<string, string>> headers)
    {
        if (_ongoingNavigation != navigationId || IsDestroyed || parameters.EarlyHints is not null)
            return;

        parameters.EarlyHints = EarlyHintPreloads.Process(this, request.CurrentUrl, headers, request.CookieContext?.CookieJar);
    }

    /// <summary>
    /// Processes a response of the fetch of a navigation (https://html.spec.whatwg.org/multipage/browsing-the-web.html#create-navigation-params-by-fetching),
    /// unless the navigation was aborted: each response, including the redirects, is checked by the opener policy (of a
    /// top-level navigable) and by the cross-origin resource policy (of a child navigable). The redirects to an HTTP(S) URL
    /// are followed; a redirect to a URL whose scheme is not a fetch scheme is handed off to external software (the
    /// navigation ends), and a redirect to another fetch scheme (e.g. <c>data:</c>) is a network error.
    /// </summary>
    private void ProcessNavigationResponse(int navigationId, UrlRecord url, FetchRequest request, DocumentParameters parameters, FetchResponse response, CancellationToken cancellationToken)
    {
        if (_ongoingNavigation != navigationId || IsDestroyed)
            return;

        // The early hints received before the response are processed first
        request.ProcessPendingEarlyHints();

        // The client hints of the response; the navigation is restarted when its request did not have the critical ones
        if (ProcessNavigationResponseClientHints(navigationId, url, request, parameters, response, cancellationToken))
            return;

        var internalResponse = response.Internal;
        var blockedByOpenerPolicy = false;
        if (!response.IsNetworkError)
        {
            var responseUrl = internalResponse.Url ?? request.CurrentUrl;
            Html.NavigationalPrefetch.ProcessClearSiteData(this, responseUrl, internalResponse.HeaderList, isNavigation: true);
            parameters.OpenerPolicy = null;
            parameters.OpenerPolicyReportingDocument = null;
            if (!ApplyOpenerPolicy(responseUrl, parameters, internalResponse.HeaderList, referrer: request.Referrer is "no-referrer" or "client" ? "" : request.Referrer))
            {
                // The opener policy of the response cannot be combined with the sandboxing flags: the error document keeps
                // the policy, so that a popup is still cut from its opener
                blockedByOpenerPolicy = true;
                response = FetchResponse.NetworkError();
            }
            else if (IsBlockedByResourcePolicy(responseUrl, internalResponse.HeaderList))
            {
                response = FetchResponse.NetworkError();
            }
            else if (internalResponse.Status is 301 or 302 or 303 or 307 or 308)
            {
                var locationUrl = internalResponse.GetLocationUrl(request.CurrentUrl.Fragment, out var failure);
                if (failure)
                {
                    response = FetchResponse.NetworkError();
                }
                else if (locationUrl is { Scheme: "http" or "https" } && request.Client is { ContentSecurityPoliciesOrNull: not null } sourceDocument
                    && ContentSecurityPolicy.ShouldBlockNavigationRequest(sourceDocument, request.Url, locationUrl, request.IsFormSubmission, request.RedirectCount + 1))
                {
                    // https://html.spec.whatwg.org/multipage/browsing-the-web.html#create-navigation-params-by-fetching: the
                    // pre-navigation checks of the policies of the source run for each URL of the redirect chain
                    response = FetchResponse.NetworkError();
                }
                else if (locationUrl is { Scheme: "http" or "https" })
                {
                    // https://wicg.github.io/scroll-to-text-fragment/#extracting-the-fragment-directive: the fragment directive
                    // of the location URL replaces the one of the navigation. A location URL without fragment inherits the
                    // fragment of the request, and keeps its fragment directive, as in the browsers (the specification
                    // removes it).
                    if (AreTextDirectivesEnabled && internalResponse.GetLocationUrl(requestFragment: null, out _) is { Fragment: not null } locationWithFragment)
                    {
                        parameters.FragmentDirective = TextDirectives.RemoveFragmentDirective(locationWithFragment);
                    }

                    // The preloads of the early hints are kept after a same-origin redirect, and discarded after a cross-origin
                    // redirect (the early hints of the next response are then processed)
                    if (parameters.EarlyHints is { } earlyHints && locationUrl.SerializeOrigin() != request.CurrentUrl.SerializeOrigin())
                    {
                        earlyHints.Discard();
                        parameters.EarlyHints = null;
                    }

                    // The reserved environment of another origin is discarded: a new one is created for the location URL
                    if (request.ReservedClient is { } reservedClient && reservedClient.Origin != locationUrl.SerializeOrigin())
                    {
                        request.ReservedClient = new ReservedClient(locationUrl.SerializeOrigin());
                        parameters.ReservedClient = request.ReservedClient;
                    }
                    else if (request.ReservedClient is { } sameOriginReservedClient)
                    {
                        // As in the browsers, the service worker that handled a request does not control the document of a
                        // location out of its scope: the fetch of the location sets the active service worker again when a
                        // registration matches it (https://w3c.github.io/ServiceWorker/#handle-fetch only sets it)
                        sameOriginReservedClient.ActiveServiceWorker = null;
                    }

                    // https://fetch.spec.whatwg.org/#http-redirect-fetch: the timing of the redirects, which is not exposed
                    // when a redirect is cross-origin
                    if (parameters.Timing is { } redirectTiming)
                    {
                        if (redirectTiming.RedirectStart == 0)
                        {
                            redirectTiming.RedirectStart = redirectTiming.FetchStart;
                        }

                        redirectTiming.RedirectCount++;
                        redirectTiming.Redirects.Add((request.CurrentUrl, HeaderList.GetDecodeAndSplit(internalResponse.HeaderList, "Timing-Allow-Origin") ?? []));
                        redirectTiming.RedirectEnd = redirectTiming.FetchStart = EventLoop.TimeProvider.GetTimestamp();
                    }

                    // The redirects are followed in parallel: the next response is processed without queuing a task
                    Fetching.WhenCompleted(Fetching.ProcessNextManualRedirectAsync(request, response, cancellationToken), next => ProcessNavigationResponse(navigationId, url, request, parameters, next, cancellationToken), static task => task());
                    return;
                }
                else if (locationUrl is not null)
                {
                    if (locationUrl.Scheme is not ("about" or "blob" or "data" or "file"))
                    {
                        _loaderCancellation?.Dispose();
                        _loaderCancellation = null;
                        EndNavigationWithoutDocument();
                        return;
                    }

                    response = FetchResponse.NetworkError();
                }
            }
        }

        if (response.IsNetworkError)
        {
            // The body of a blocked response is not read
            ResponseBodies.Discard(internalResponse.Resource);
        }

        if (response.IsNetworkError && !blockedByOpenerPolicy)
        {
            // The document of a network error has no opener policy
            parameters.OpenerPolicy = null;
            parameters.OpenerPolicyEnforcementResult = null;
        }

        // The referrer of the document is the referrer of the request, which is determined again for each URL of the redirect
        // chain (https://fetch.spec.whatwg.org/#main-fetch, step 9)
        parameters.Referrer = request.Referrer is "no-referrer" or "client" ? "" : request.Referrer;
        parameters.HasCrossOriginRedirects = HasCrossOriginRedirects(request.RedirectChain);
        if (parameters.Timing is { } timing)
        {
            // The request was handled by a service worker: its fetch event is dispatched once the worker is running and activated
            if (request.Timing.ServiceWorkerStart != 0)
            {
                timing.WorkerStart = request.Timing.ServiceWorkerStart;
                timing.FetchStart = Math.Max(timing.FetchStart, Math.Max(request.Timing.ServiceWorkerStart, request.Timing.ServiceWorkerReady));
            }

            // The router rules of the service worker (https://w3c.github.io/ServiceWorker/#handle-fetch, step 15)
            timing.WorkerRouterEvaluationStart = request.Timing.ServiceWorkerRouterEvaluationStart;
            timing.WorkerCacheLookupStart = request.Timing.ServiceWorkerCacheLookupStart;
            timing.WorkerMatchedRouterSource = request.Timing.ServiceWorkerMatchedRouterSource;
            timing.WorkerFinalRouterSource = request.Timing.ServiceWorkerFinalRouterSource;
            timing.IsAnsweredByServiceWorker = request.IsAnsweredByServiceWorker;
            timing.CacheState = internalResponse.CacheState;

            timing.ResponseStart = timing.PrefetchResponseStart != 0 ? timing.PrefetchResponseStart : EventLoop.TimeProvider.GetTimestamp();
            timing.FirstInterimResponseStart = timing.PrefetchResponseStart != 0 ? 0 : request.Timing.FirstInterimNetworkResponseStart;
            timing.HasCrossOriginRedirects = Fetching.HasRedirectTaintedOrigin(request);
            timing.HasNoReferrer = request.Client is not null && request.Referrer == "no-referrer";
        }

        // https://privacycg.github.io/storage-access-headers/#navigation-integration: the environment of the document has
        // storage access when the response activates it (Activate-Storage-Access: load), or when the document that had storage
        // access navigated its own navigable to its origin without cross-origin redirect (e.g. a reload)
        parameters.HasStorageAccess = !response.IsNetworkError
            && (StorageAccess.PerformLoadCheck(request.StorageAccessStatus, response.Internal.HeaderList)
                || (parameters is { SourceHasStorageAccess: true, StorageAccessOrigin: { } storageAccessOrigin } && request.RedirectChain.All(redirectUrl => OriginRecord.IsSameOrigin(OriginRecord.FromUrl(redirectUrl), storageAccessOrigin))));

        var resource = response.ToDocumentResource();

        // https://html.spec.whatwg.org/multipage/document-lifecycle.html#initialise-the-document-object: the URL of the document
        // is the current URL of the request, not the URL of the response (a service worker may respond with the response of
        // another URL)
        if (!response.IsNetworkError && internalResponse.Url is { } finalResponseUrl && !UrlEquals(finalResponseUrl, request.CurrentUrl, excludeFragments: true))
        {
            parameters.PrefetchNavigationUrl ??= request.CurrentUrl;
        }

        // https://html.spec.whatwg.org/multipage/browsing-the-web.html#create-navigation-params-by-fetching: the timing of the
        // navigation started by an iframe or frame element is reported to the document of the element when the timing allow
        // check passed. Otherwise the element reports a fallback timing when its load event is fired.
        if (_containerResourceTiming is { } containerResourceTiming && ReferenceEquals(containerResourceTiming.Request, request)
            && resource is not null && !request.TimingAllowFailed && !HasNoDocument(resource))
        {
            _containerResourceTiming = null;
            var containerTiming = ResourceTiming.Start(containerResourceTiming.Window, request, containerResourceTiming.InitiatorType);

            // The timing of an HTML document whose body arrives over time is reported at the end of its body
            // (https://fetch.spec.whatwg.org/#fetch-finale)
            if (containerTiming is not null && resource is { ContentBytes: not null, RemainingContentBytes: not null } && (GetComputedMimeType(resource)?.Essence ?? "text/html") == "text/html")
            {
                parameters.ProcessResponseEndOfBody = bodySize => containerTiming.ReportEndOfBody(response, (long)bodySize);
            }
            else
            {
                containerTiming?.Report(response);
            }
        }

        ProcessResponse(navigationId, url, parameters, resource, checkedByNavigationFetch: true);
    }

    /// <summary>
    /// Processes the response of a navigation, unless the navigation was aborted: the response of the fetch of the navigation
    /// (<paramref name="checkedByNavigationFetch"/>), or the response fetched by the container (an <c>embed</c> or
    /// <c>object</c> element). A null response is a network error.
    /// </summary>
    private void ProcessResponse(int navigationId, UrlRecord url, DocumentParameters parameters, DocumentResource? resource, bool checkedByNavigationFetch = false, bool resumedAfterPrerendering = false)
    {
        if (_ongoingNavigation != navigationId || IsDestroyed)
            return;

        // https://wicg.github.io/nav-speculation/prerendering.html#navigate-delay-cross-origin-iframes: the document of a
        // child navigable of a prerendering traversable that is cross-origin with its container document is created when
        // the page is activated (its request is sent), unless its container document opted in
        if (!resumedAfterPrerendering && IsPrerenderingChildResponseDelayed(url, resource, out var prerenderingDocument))
        {
            prerenderingDocument.RunAfterPrerendering(() => ProcessResponse(navigationId, url, parameters, resource, checkedByNavigationFetch, resumedAfterPrerendering: true));
            return;
        }

        _ongoingNavigation = 0;
        _loaderCancellation?.Dispose();
        _loaderCancellation = null;

        // https://wicg.github.io/nav-speculation/prerendering.html#navigation-patches: a response that cannot be prerendered
        // cancels the prerendering
        if (Parent is null && IsPrerendering && !IsPrerenderingResponseAllowed(url, resource))
        {
            ResponseBodies.Discard(resource);
            CancelPrerendering();
            return;
        }

        if (Parent is null && IsPrerendering && PrerenderRecord is { ResponseSearchVariance: null } prerenderRecord && resource is not null)
        {
            prerenderRecord.ResponseSearchVariance = Html.UrlSearchVariance.Obtain(resource.Headers);
        }

        if (resource is null)
        {
            // A network error: an error document, whose origin is opaque
            resource = new DocumentResource("");
            parameters.OpaqueOrigin = true;
            parameters.IsNetworkError = true;
        }
        else if (HasNoDocument(resource))
        {
            // The navigation ends: the active document stays. The container reports the timing of a response without content
            // (its load event is not fired); a download is not reported. The rest of a body that arrives over time is not read,
            // unless the response is handled as a download.
            AbandonOngoingTraversal();
            _isTraversalOngoing = false;
            if (!(resource.StatusCode is not (204 or 205) && TryHandleNavigationAsDownload(url, parameters, resource)))
            {
                ResponseBodies.Discard(resource);
            }

            if (resource.StatusCode is 204 or 205)
            {
                ReportContainerResourceTimingFallback(resource);
            }
            else
            {
                _containerResourceTiming = null;
            }

            EndNavigationWithoutDocument();
            return;
        }
        else if (resource.Url is not null)
        {
            url = UrlParser.Parse(resource.Url, baseUrl: null) ?? url;

            // The response fetched by a container followed redirects: the referrer is determined again for each URL of the
            // redirect chain (https://fetch.spec.whatwg.org/#main-fetch, step 9), which is the referrer of the document
            foreach (var redirectUrl in checkedByNavigationFetch ? [] : resource.RedirectUrls.Append(resource.Url))
            {
                if (parameters.Referrer.Length == 0 || UrlParser.Parse(parameters.Referrer, baseUrl: null) is not { } referrer || UrlParser.Parse(redirectUrl, baseUrl: null) is not { } currentUrl)
                    break;

                parameters.Referrer = ReferrerPolicies.DetermineReferrer(referrer, currentUrl, parameters.RequestReferrerPolicy) ?? "";
            }
        }

        // The document of a navigational prefetch that was not redirected has the URL of the navigation, which may differ from
        // the prefetched URL by its fragment or by its query (No-Vary-Search); the document of a response that a service
        // worker fetched from another URL has the URL of the request
        if (parameters.PrefetchNavigationUrl is { } prefetchNavigationUrl)
        {
            url = prefetchNavigationUrl;
        }

        // As in the browsers, the credentials of the URL of a fetched document (https://user:pass@host/) authenticate its request
        // but are not in the URL of the document: its relative URLs (e.g. of fetch(), which rejects the URLs that include
        // credentials) do not inherit them
        if (url.IncludesCredentials && url.Scheme is "http" or "https")
        {
            url = url.Clone();
            url.Username = "";
            url.Password = "";
        }

        // The opener policy and the cross-origin resource policy of the responses of the fetch of a navigation are checked by
        // ProcessNavigationResponse. The response of a child navigable is checked by the frame-ancestors directives of its
        // policies, by the embedder policy of its container document and by its X-Frame-Options header.
        if (!parameters.OpaqueOrigin && (IsNavigationResponseBlocked(url, resource.Headers, resource.StatusCode, checkResourcePolicy: !checkedByNavigationFetch, parameters) || (!checkedByNavigationFetch && !ApplyOpenerPolicy(url, parameters, resource.Headers))))
        {
            // A network error: an error document, whose origin is opaque
            ResponseBodies.Discard(resource);
            resource = new DocumentResource("");
            parameters.OpaqueOrigin = true;
            parameters.IsNetworkError = true;
            parameters.Headers = [];
        }

        LoadDocument(url, parameters, resource);
    }

    /// <summary>
    /// The pending resource timing of the navigation started by the container of the navigable (the pending resource-timing
    /// start time of an <c>iframe</c> element, https://html.spec.whatwg.org/multipage/iframe-embed-object.html#iframe-pending-resource-timing-start-time,
    /// which the browsers also apply to the <c>frame</c> elements).
    /// </summary>
    private ContainerResourceTiming? _containerResourceTiming;

    private sealed class ContainerResourceTiming(Window window, string url, string initiatorType, long startTimestamp)
    {
        public Window Window { get; } = window;

        public string Url { get; } = url;

        public string InitiatorType { get; } = initiatorType;

        public long StartTimestamp { get; } = startTimestamp;

        /// <summary>The navigation started by the container, or 0 until it starts.</summary>
        public int NavigationId { get; set; }

        /// <summary>The request of the navigation, whose timing info is reported when the timing allow check passes.</summary>
        public FetchRequest? Request { get; set; }
    }

    /// <summary>
    /// Sets the pending resource timing of a navigation started by the container (https://html.spec.whatwg.org/multipage/iframe-embed-object.html#navigate-an-iframe-or-frame):
    /// the navigations to the URLs that are not HTTP(S) URLs are not reported.
    /// </summary>
    internal void StartContainerResourceTiming(Element container, UrlRecord? url)
    {
        _containerResourceTiming = null;
        if (url is { Scheme: "http" or "https" } && container.NodeDocument.RelevantWindow is { } window && ReferenceEquals(window.AssociatedDocument, container.NodeDocument))
        {
            _containerResourceTiming = new ContainerResourceTiming(window, url.Serialize(), container.LocalName, EventLoop.TimeProvider.GetTimestamp());
        }
    }

    /// <summary>Discards the pending resource timing of the container when its navigation did not start (e.g. a navigation to a fragment).</summary>
    internal void DiscardUnstartedContainerResourceTiming()
    {
        if (_containerResourceTiming is { NavigationId: 0 })
        {
            _containerResourceTiming = null;
        }
    }

    /// <summary>
    /// Reports the fallback timing of the navigation started by the container, when its timing was not reported (the timing
    /// allow check failed, or the navigation failed): https://html.spec.whatwg.org/multipage/iframe-embed-object.html#iframe-load-event-steps.
    /// </summary>
    /// <param name="resource">
    /// The response when it does not create a document (204 or 205): its status and its content type are exposed when no URL of the
    /// redirect chain is cross-origin (https://fetch.spec.whatwg.org/#fetch-finale).
    /// </param>
    internal void ReportContainerResourceTimingFallback(DocumentResource? resource = null)
    {
        if (_containerResourceTiming is not { } timing)
            return;

        _containerResourceTiming = null;
        if (ReferenceEquals(timing.Window.AssociatedDocument?.RelevantWindow, timing.Window) && timing.Window.Document.IsFullyActive)
        {
            if (timing.Request is not { } request || !ResourceTiming.IsNavigationExposedToContainer(request))
            {
                resource = null;
            }

            ResourceTiming.MarkFallback(timing.Window, timing.Url, timing.InitiatorType, timing.StartTimestamp, resource);
        }
    }

    /// <summary>The navigation ends without a new document: the active document stays.</summary>
    private void EndNavigationWithoutDocument()
    {
        AbandonOngoingTraversal();
        _isTraversalOngoing = false;
        _ongoingNavigation = 0;
        EndNavigationTelemetry(WebPlatformTelemetry.NavigationOutcomeNoDocument);
        Document.FireSuppressedContainerLoadEvent();
        if (IsDelayingLoadEvents)
        {
            IsDelayingLoadEvents = false;
            Parent?.Document.TryQueueLoadEvent();
        }

        NavigationEndedWithoutDocument?.Invoke();
    }

    /// <summary>
    /// Handles the response of a navigation whose <c>Content-Disposition</c> is <c>attachment</c> as a download
    /// (https://html.spec.whatwg.org/multipage/browsing-the-web.html#populating-a-session-history-entry) when the source
    /// document, the final sandboxing flags of the navigation and the application (<see cref="BrowsingContextOptions.DownloadStarted"/>)
    /// allow it.
    /// </summary>
    /// <returns>Whether the response was handed to the application, which then reads the rest of its body.</returns>
    private bool TryHandleNavigationAsDownload(UrlRecord url, DocumentParameters parameters, DocumentResource resource)
    {
        if (Options.DownloadStarted is not { } downloadStarted || !parameters.SourceAllowsDownloading)
            return false;

        if ((GetFinalSandboxingFlags(resource.Headers, parameters.TargetSandboxingFlags) & SandboxingFlags.Downloads) != SandboxingFlags.None)
            return false;

        // The application saves the download, also when the user closes the tab that has no document
        (resource.RemainingContentBytes as IDiscardableBody)?.DetachFromPage();
        downloadStarted(CallbackContext.For(this), new Download(resource.Url ?? url.Serialize(), filename: null, resource));
        return true;
    }

    /// <summary>
    /// Returns whether a response does not create a document
    /// (https://html.spec.whatwg.org/multipage/browsing-the-web.html#populating-a-session-history-entry): a 204 or 205
    /// status, or a download, which is not saved: a <c>Content-Disposition</c> header whose type is <c>attachment</c>, or a
    /// binary resource (its computed MIME type is <c>application/octet-stream</c>, which is not rendered: it is handed off to
    /// external software, and the browsers download it).
    /// </summary>
    private static bool HasNoDocument(DocumentResource resource)
    {
        if (resource.StatusCode is 204 or 205)
            return true;

        if (GetComputedMimeType(resource) is { Essence: "application/octet-stream" })
            return true;

        // https://httpwg.org/specs/rfc6266.html#header.field.definition: the disposition type is the token before the parameters
        if (HeaderList.Get(resource.Headers, "Content-Disposition") is not { } contentDisposition)
            return false;

        var semicolon = contentDisposition.IndexOf(';', StringComparison.Ordinal);
        return Infra.InfraAscii.EqualsIgnoreAsciiCase(Infra.MimeType.TrimHttpWhitespace(semicolon < 0 ? contentDisposition : contentDisposition.AsSpan(0, semicolon)), "attachment");
    }

    /// <summary>
    /// Returns the computed MIME type of the response of a navigation (https://mimesniff.spec.whatwg.org/#mime-type-sniffing-algorithm),
    /// or null when the response has no <c>Content-Type</c> (an HTML document: the handlers of the tests often omit it). A
    /// <c>Content-Type</c> that gives no MIME type (e.g. <c>*/*</c>) is sniffed from the bytes of the resource (an HTML document,
    /// else a text or binary resource). A <c>text/plain</c> type sent as Apache sends it by default (the check-for-apache-bug flag,
    /// https://mimesniff.spec.whatwg.org/#supplied-mime-type-detection-algorithm) is <c>application/octet-stream</c> when the
    /// first bytes of the resource contain binary data, unless the response has <c>X-Content-Type-Options: nosniff</c>.
    /// </summary>
    private static Infra.MimeType? GetComputedMimeType(DocumentResource resource)
    {
        if (HeaderList.Get(resource.Headers, "Content-Type") is not { } contentType)
            return null;

        if (resource.MimeType is not { } mimeType)
        {
            var sniffedType = EmbeddedResources.SniffType(GetContentBytes(resource));
            return Infra.MimeType.Parse(sniffedType == "image/*" ? "application/octet-stream" : sniffedType);
        }

        if (contentType is "text/plain" or "text/plain; charset=ISO-8859-1" or "text/plain; charset=iso-8859-1" or "text/plain; charset=UTF-8"
            && !HeaderList.DetermineNosniff(resource.Headers) && EmbeddedResources.IsBinary(GetContentBytes(resource)))
        {
            return Infra.MimeType.Parse("application/octet-stream");
        }

        return mimeType;

        static ReadOnlySpan<byte> GetContentBytes(DocumentResource resource)
            => resource.ContentBytes is { } contentBytes ? contentBytes.Span : System.Text.Encoding.UTF8.GetBytes(resource.Content ?? "");
    }

    /// <summary>
    /// Creates the document of a navigation and loads it (https://html.spec.whatwg.org/multipage/document-lifecycle.html#loading-a-document).
    /// </summary>
    /// <returns>The new active document.</returns>
    private Document LoadDocumentCore(UrlRecord url, DocumentParameters parameters, DocumentResource resource)
    {
        // The URL of a redirect has its fragment directive (see ProcessNavigationResponse), which is not part of the URL of the
        // document
        if (AreTextDirectivesEnabled && TextDirectives.HasFragmentDirective(url))
        {
            url = url.Clone();
            _ = TextDirectives.RemoveFragmentDirective(url);
        }

        var mimeType = GetComputedMimeType(resource);
        var contentType = mimeType?.Essence ?? "text/html";
        var charset = mimeType?.GetParameter("charset");
        if (HeaderList.Get(resource.Headers, "Last-Modified") is { } lastModified)
        {
            parameters.LastModified = HeaderList.ParseHttpDate(lastModified);
        }

        parameters.Headers = resource.Headers;
        parameters.AddressSpace = resource.AddressSpace;
        parameters.Status = resource.StatusCode;

        // The timing of the response: a body that arrives over time ends later (see Document.MarkNavigationResponseEnd)
        var responseTime = EventLoop.TimeProvider.GetTimestamp();
        var loadTiming = parameters.Timing ??= DocumentLoadTimingInfo.CreateImmediate(responseTime);
        if (loadTiming.ResponseStart == 0)
        {
            loadTiming.ResponseStart = responseTime;
        }

        var isStreamed = contentType == "text/html" && resource is { ContentBytes: not null, RemainingContentBytes: not null };

        // The body of a prefetched response arrived with the response, before the navigation
        loadTiming.ResponseEnd = isStreamed ? 0 : loadTiming.PrefetchResponseStart != 0 ? loadTiming.ResponseStart : responseTime;
        parameters.BodySize = isStreamed ? null : (ulong)(resource.ContentBytes?.Length ?? System.Text.Encoding.UTF8.GetByteCount(resource.Content ?? ""));
        if (ReferrerPolicies.ParseHeader(resource.Headers) is { Length: > 0 } referrerPolicy)
        {
            parameters.ReferrerPolicy = referrerPolicy;
        }

        // The spec makes the language unknown when the header lists several languages, but the browsers use the first one
        if (HeaderList.GetDecodeAndSplit(resource.Headers, "Content-Language") is [{ Length: > 0 } contentLanguage, ..])
        {
            parameters.ContentLanguage = contentLanguage;
        }

        _pendingDocumentParameters = parameters;
        try
        {
            if (mimeType is { IsXml: true })
            {
                var encoding = WebEncodingId.Utf8;
                var content = resource.Content ?? DecodeXml(resource.ContentBytes!.Value.Span, charset, out encoding);
                LoadXmlDocument(url, content, contentType, encoding);
                return Document;
            }

            var parser = new HtmlDocumentParser(new HtmlParserOptions
            {
                BrowsingContext = this,
                Url = url.Serialize(),
                ScriptingEnabled = ScriptingEnabled,
                TransportEncoding = charset,
                EncodingDetector = Options.EncodingDetector,
            });

            if (contentType == "text/html" && resource.ContentBytes is { } streamedBytes && resource.RemainingContentBytes is { } remainingBytes)
            {
                // A response that arrives over time is parsed as its chunks arrive
                parser.Parse(streamedBytes, remainingBytes).AddNavigationResponseBytes(streamedBytes.Length);
            }
            else if (contentType == "text/html" && resource.ContentBytes is { } bytes)
            {
                // https://html.spec.whatwg.org/multipage/parsing.html#determining-the-character-encoding
                parser.Parse(bytes.Span);
            }
            else if (contentType == "text/html")
            {
                parser.Parse(resource.Content!);
            }
            else if (contentType is "text/plain" or "text/css" or "text/vtt" || mimeType is { IsJavaScript: true } || IsJson(mimeType))
            {
                // https://html.spec.whatwg.org/multipage/browsing-the-web.html#loading-a-document: the text documents (plain text,
                // style sheets, scripts, JSON, WebVTT).
                // https://html.spec.whatwg.org/multipage/document-lifecycle.html#read-text: the text is in a pre element, and the
                // encoding of the document is the one of the bytes. As in the browsers, the lines wrap.
                var encoding = WebEncodingId.Utf8;
                // JSON is always UTF-8 (https://www.rfc-editor.org/rfc/rfc8259#section-8.1): the charset parameter is ignored
                var text = resource.Content ?? Decode(resource.ContentBytes!.Value.Span, IsJson(mimeType) ? null : charset, out encoding);
                parameters.ContentType = contentType;
                parameters.IsTextDocument = true;
                var textDocument = parser.Parse("<pre style=\"word-wrap: break-word; white-space: pre-wrap;\">\n" + WebUtility.HtmlEncode(text));
                textDocument.Encoding = encoding;
            }
            else if (GetMediaDocumentHostElement(contentType) is { } hostElement)
            {
                // https://html.spec.whatwg.org/multipage/document-lifecycle.html#read-media: a document in no-quirks mode whose
                // body contains an element for the media, which fetches the resource; the media plays automatically, with controls
                // The element uses the response of the navigation instead of fetching the resource again
                var attributes = hostElement == "img" ? "" : " controls autoplay";
                parameters.MediaDocumentResource = resource;
                parameters.ContentType = contentType;
                _ = parser.Parse($"<!DOCTYPE html><html><head></head><body><{hostElement} src=\"{WebUtility.HtmlEncode(url.Serialize())}\"{attributes}></body></html>");
            }
            else
            {
                // https://html.spec.whatwg.org/multipage/document-lifecycle.html#read-ua-inline: there is no rendering of the other types
                parser.Parse("");
            }
        }
        finally
        {
            _pendingDocumentParameters = null;
        }

        return Document;
    }

    /// <summary>
    /// The element for the media of a media document (https://html.spec.whatwg.org/multipage/document-lifecycle.html#read-media):
    /// <c>img</c> for a supported image type, <c>video</c> or <c>audio</c> for a type the media backend of the browsing context
    /// can play (<see cref="BrowsingContextOptions.MediaBackend"/>), else null (the type has no rendering).
    /// </summary>
    private string? GetMediaDocumentHostElement(string contentType)
    {
        if (contentType.StartsWith("image/", StringComparison.Ordinal))
            return HtmlImageElement.IsSupportedImageType(contentType) ? "img" : null;

        if (Options.MediaBackend is not { } backend || !(contentType.StartsWith("video/", StringComparison.Ordinal) || contentType.StartsWith("audio/", StringComparison.Ordinal) || contentType == "application/ogg"))
            return null;

        if (backend.CanPlayType(contentType, []) == Media.MediaTypeSupport.NotSupported)
            return null;

        return contentType.StartsWith("audio/", StringComparison.Ordinal) ? "audio" : "video";
    }

    /// <summary>https://html.spec.whatwg.org/multipage/document-lifecycle.html#read-xml</summary>
    private void LoadXmlDocument(UrlRecord url, string content, string contentType, WebEncodingId encoding)
    {
        if (TryLoadXsltDocument(url, content, contentType, encoding))
            return;

        var document = XmlDocumentParser.CreateDocument(new XmlParserOptions { Url = url.Serialize(), ContentType = contentType, BrowsingContext = this });
        document.Encoding = encoding;
        new Html.Parsing.XmlScriptingParser(document, content, runTheEnd: ReferenceEquals(document.BrowsingContext, this)).Start();
    }

    private static bool IsJson(Infra.MimeType? mimeType) => mimeType is not null && (mimeType.Subtype.EndsWith("+json", StringComparison.Ordinal) || mimeType.Essence is "application/json" or "text/json");

    /// <summary>
    /// Decodes an XML document (https://html.spec.whatwg.org/multipage/document-lifecycle.html#read-xml): the byte order mark,
    /// then the charset parameter, then the encoding of the XML declaration, then UTF-8. A byte sequence that is not valid in
    /// the encoding is a fatal error (https://www.w3.org/TR/xml/#charencoding): the text ends at the error with U+FFFF, a
    /// character that XML does not allow, so the parser reports a well-formedness error there (Acid3 test 70).
    /// </summary>
    private static string DecodeXml(ReadOnlySpan<byte> bytes, string? charset, out WebEncodingId encoding)
    {
        var bomLength = WebEncodingRegistry.SniffBom(bytes, out encoding);
        if (bomLength == 0 && (charset is null || !WebEncodingRegistry.TryGetEncoding(charset, out encoding)))
        {
            encoding = XmlHttpRequest.GetXmlEncoding(bytes) ?? WebEncodingId.Utf8;
        }

        var builder = new StringBuilder(bytes.Length);
        if (!WebEncodingRegistry.CreateDecoder(encoding, fatal: true).DecodeTo(bytes[bomLength..], builder, flush: true))
        {
            builder.Append('￿');
        }

        return builder.ToString();
    }

    private static string Decode(ReadOnlySpan<byte> bytes, string? charset, out WebEncodingId encoding)
    {
        var bomLength = WebEncodingRegistry.SniffBom(bytes, out encoding);
        if (bomLength == 0 && (charset is null || !WebEncodingRegistry.TryGetEncoding(charset, out encoding)))
        {
            encoding = WebEncodingId.Utf8;
        }

        return WebEncodingRegistry.CreateDecoder(encoding).DecodeToString(bytes[bomLength..]);
    }

    /// <summary>https://html.spec.whatwg.org/multipage/iframe-embed-object.html#determining-the-iframe-element-referrer-policy</summary>
    private string GetIframeElementReferrerPolicy() => (Container as HtmlIFrameElement)?.ReferrerPolicy ?? "";

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/dom.html#internal-ancestor-origin-objects-list-creation-steps: the origin of the
    /// container document, followed by its own list. The origin of the container document is masked (a new opaque origin) when
    /// the referrer policy of the iframe is "no-referrer", or "same-origin" and the documents are cross-origin; the ancestors that
    /// follow it and are same origin with it are masked as well.
    /// </summary>
    internal IReadOnlyList<OriginRecord> CreateInternalAncestorOriginObjectsList(Document document, string referrerPolicy)
    {
        if (Container?.NodeDocument is not { } parentDocument)
            return [];

        var parentOrigin = parentDocument.Origin;
        var masked = referrerPolicy == "no-referrer" || (referrerPolicy == "same-origin" && !OriginRecord.IsSameOrigin(parentOrigin, document.Origin));
        var output = new List<OriginRecord>(parentDocument.InternalAncestorOriginObjects.Count + 1) { masked ? OriginRecord.CreateOpaque() : parentOrigin };
        foreach (var ancestorOrigin in parentDocument.InternalAncestorOriginObjects)
        {
            if (masked && OriginRecord.IsSameOrigin(ancestorOrigin, parentOrigin))
            {
                output.Add(OriginRecord.CreateOpaque());
                continue;
            }

            output.Add(ancestorOrigin);
            masked = false;
        }

        return output;
    }

    /// <summary>
    /// Whether the environment of a new document of this browsing context is a secure context
    /// (https://html.spec.whatwg.org/multipage/webappapis.html#secure-context): the document and the documents of the
    /// ancestors are potentially trustworthy.
    /// </summary>
    private bool IsSecureContext(Document document)
    {
        for (var current = document; current is not null; current = ReferenceEquals(current, document) ? Container?.NodeDocument : current.BrowsingContext?.Container?.NodeDocument)
        {
            if (!current.IsPotentiallyTrustworthyForSecureContext())
                return false;
        }

        return true;
    }

    /// <summary>
    /// Whether a document is a local file (a file: URL), or an about:blank or about:srcdoc document of the same origin as its
    /// parent document that is a local file: the documents that may load and navigate to the local files. A sandboxed
    /// document (an opaque origin) may not.
    /// </summary>
    internal static bool IsLocalFileDocument(Document document)
    {
        for (var current = document; ;)
        {
            if ((current.ActiveSandboxingFlags & SandboxingFlags.Origin) != SandboxingFlags.None)
                return false;

            if (current.UrlRecord.Scheme == "file")
                return true;

            if (!MatchesAboutBlank(current.UrlRecord) && !MatchesAboutSrcdoc(current.UrlRecord))
                return false;

            if (current.BrowsingContext?.Parent?.Document is not { } parent || !OriginRecord.IsSameOrigin(parent.Origin, current.Origin))
                return false;

            current = parent;
        }
    }

    /// <summary>https://html.spec.whatwg.org/multipage/urls-and-fetching.html#matches-about:blank</summary>
    internal static bool MatchesAboutBlank(UrlRecord url) => url.Scheme == "about" && url.OpaquePath == "blank" && url.Username.Length == 0 && url.Password.Length == 0 && url.Host is null;

    /// <summary>https://html.spec.whatwg.org/multipage/urls-and-fetching.html#matches-about:srcdoc</summary>
    internal static bool MatchesAboutSrcdoc(UrlRecord url) => url.Scheme == "about" && url.OpaquePath == "srcdoc" && url.Query is null && url.Username.Length == 0 && url.Password.Length == 0 && url.Host is null;

    /// <summary>https://url.spec.whatwg.org/#concept-url-equals</summary>
    internal static bool UrlEquals(UrlRecord a, UrlRecord b, bool excludeFragments) => a.Serialize(excludeFragments) == b.Serialize(excludeFragments);

    /// <summary>
    /// Initializes a document created by a parser for this browsing context ("create and initialize a Document object"),
    /// and makes it the active document.
    /// </summary>
    /// <param name="document">The new document.</param>
    internal void InitializeDocument(Document document)
    {
        var activeDocument = Document;

        // https://html.spec.whatwg.org/multipage/document-lifecycle.html#initialise-the-document-object: a new registry
        document.CustomElementRegistryStorage = new CustomElementRegistry(document);

        // https://wicg.github.io/page-lifecycle/#initialize-the-document-object: the document of a discarded browsing context
        if (_wasDiscarded)
        {
            _wasDiscarded = false;
            document.WasDiscarded = true;
        }
        var parameters = _pendingDocumentParameters ?? new DocumentParameters
        {
            HistoryHandling = activeDocument.IsInitialAboutBlank ? NavigationHistoryBehavior.Replace : NavigationHistoryBehavior.Push,
        };

        if (parameters.ContentType is { } contentType)
        {
            document.ContentType = contentType;
        }

        document.AboutBaseUrl = parameters.AboutBaseUrl;
        document.OriginDocument = parameters.OriginDocument;
        document.OpaqueOrigin = parameters.OpaqueOrigin;
        document.IsNetworkErrorDocument = parameters.IsNetworkError;
        document.WasCreatedViaCrossOriginRedirects = parameters.HasCrossOriginRedirects;
        document.ProcessNavigationResponseEndOfBody = parameters.ProcessResponseEndOfBody;

        // https://html.spec.whatwg.org/multipage/browsing-the-web.html#determining-the-origin: a sandboxed document has a new
        // opaque origin. The sandboxing flags are the ones of the iframe container and of the CSP of the response.
        var sandboxingFlags = GetFinalSandboxingFlags(parameters.Headers, parameters.TargetSandboxingFlags);
        if (parameters.PolicyContainer is { IsEmpty: false } inheritedPolicyContainer)
        {
            sandboxingFlags |= GetContentSecurityPolicySandboxingFlags(inheritedPolicyContainer);
        }

        // https://w3c.github.io/webappsec-cspee/#html-integration: the required CSP is enforced by the document, unless the
        // policies of its response subsume it (its sandbox directive applies to the document)
        var enforcedRequiredPolicy = GetEnforcedRequiredContentSecurityPolicy(document, parameters);
        if (enforcedRequiredPolicy?.GetDirectiveValue("sandbox") is { } requiredSandbox)
        {
            sandboxingFlags |= Sandboxing.ParseSandboxingDirective(string.Join(' ', requiredSandbox));
        }

        document.ActiveSandboxingFlags = sandboxingFlags;

        // https://html.spec.whatwg.org/multipage/webappapis.html#concept-environment-script: scripting is disabled when the
        // sandboxed scripts browsing context flag is set (the scripts do not run, and the parser parses noscript elements)
        if ((sandboxingFlags & SandboxingFlags.Scripts) != SandboxingFlags.None)
        {
            document.ScriptingEnabled = false;
        }

        if ((sandboxingFlags & SandboxingFlags.Origin) != SandboxingFlags.None)
        {
            document.OriginDocument = null;
            document.OpaqueOrigin = true;
        }

        document.Referrer = parameters.Referrer;
        document.ReferrerPolicy = parameters.ReferrerPolicy;
        document.ResponseStatus = parameters.Status;
        document.ResponseBackForwardCacheBlockingReasons = GetResponseBackForwardCacheBlockingReasons(document, parameters);
        document.MediaDocumentResource = parameters.MediaDocumentResource;

        // The text documents have no doctype but are in no-quirks mode, as in the browsers
        document.ParserCannotChangeTheMode |= parameters.IsTextDocument;

        // https://w3c.github.io/webappsec-csp/#parse-response-csp: the self-origin of the CSP list is the origin of the URL of
        // the response, also when the document is sandboxed (the documents of the local schemes keep their origin)
        if (document.UrlRecord.Scheme is "http" or "https" or "file")
        {
            document.ContentSecurityPolicySelfOrigin = OriginRecord.FromUrl(document.UrlRecord);
        }
        document.InternalAncestorOriginObjects = CreateInternalAncestorOriginObjectsList(document, parameters.IframeElementReferrerPolicy ?? GetIframeElementReferrerPolicy());
        document.OpenerPolicy = Parent is null ? parameters.OpenerPolicy ?? OpenerPolicy.Default : OpenerPolicy.Default;
        document.OpenerPolicyReportingDocument = Parent is null ? parameters.OpenerPolicyReportingDocument : null;
        document.EmbedderPolicy = parameters.EmbedderPolicy ?? EmbedderPolicy.Obtain(parameters.Headers, IsSecureContext(document));
        document.DocumentIsolationPolicy = parameters.EmbedderPolicy is not null ? parameters.DocumentIsolationPolicy : GetDocumentIsolationPolicy(parameters.Headers, IsSecureContext(document));
        document.IsCredentialless = IsCredentiallessNavigable;

        // https://html.spec.whatwg.org/multipage/document-lifecycle.html#initialise-the-document-object (and the report-only
        // policy of https://w3c.github.io/webappsec-permissions-policy/#changes-to-html): the permissions policy of the
        // navigable for the origin of the document, with the declarations of the response
        var inheritedPermissionsPolicy = PermissionsPolicyAlgorithms.CreateForNavigable(Container, document.Origin, parameters.IsContainerNavigation);
        document.PermissionsPolicyRecord = PermissionsPolicyAlgorithms.CreateFromResponse(inheritedPermissionsPolicy, document.Origin, parameters.Headers, reportOnly: false);
        document.ReportOnlyPermissionsPolicyRecord = PermissionsPolicyAlgorithms.CreateFromResponse(inheritedPermissionsPolicy, document.Origin, parameters.Headers, reportOnly: true);
        UpgradeInsecureRequests.Inherit(document, Container?.NodeDocument);

        // https://html.spec.whatwg.org/multipage/browsers.html#obtain-browsing-context-navigation
        var switchesGroup = Parent is null && parameters.OpenerPolicyEnforcementResult is { NeedsBrowsingContextGroupSwitch: true };
        if (switchesGroup)
        {
            SwitchBrowsingContextGroup(document.OpenerPolicy);
        }
        else if (Parent is null && parameters.OpenerPolicyEnforcementResult is { WouldNeedBrowsingContextGroupSwitchDueToReportOnly: true })
        {
            ActiveBrowsingContext.VirtualGroupId = BrowsingContextInstance.CreateVirtualGroupId();
        }
        document.LastModifiedTime = parameters.LastModified;
        document.ProtocolLanguage = parameters.ContentLanguage;
        document.UrlBlobEntry = parameters.BlobUrlEntry;

        // https://html.spec.whatwg.org/multipage/browsing-the-web.html#determining-navigation-params-policy-container: the
        // policies of the response, or the inherited policy container of a document of a local scheme
        if (parameters.PolicyContainer is { } policyContainer)
        {
            document.SetPolicyContainer(policyContainer);
        }
        else
        {
            document.AddContentSecurityPolicies(parameters.Headers);
        }

        if (enforcedRequiredPolicy is not null)
        {
            document.AddContentSecurityPolicy(enforcedRequiredPolicy.Serialized, reportOnly: false);
        }

        if (parameters.RequiredContentSecurityPolicy is { } requiredPolicy && !parameters.IsNetworkError)
        {
            document.RequiredContentSecurityPolicy = requiredPolicy;
        }

        // https://w3c.github.io/connection-allowlists/#html-integration ("create a policy container from a fetch response"):
        // the connection allowlists of the response, and the allowlist the container requires (the ones of an inherited policy
        // container are set above)
        if (parameters.PolicyContainer is null && !parameters.IsNetworkError)
        {
            document.AddressSpace = parameters.AddressSpace;
            document.ConnectionAllowlists = ConnectionAllowlist.ApplyRequired(ConnectionAllowlist.FromHeaders(parameters.Headers, document.UrlRecord), parameters.RequiredConnectionAllowlist, document.UrlRecord);
            if (parameters.RequiredConnectionAllowlist is not null && ConnectionAllowlist.Parse(parameters.RequiredConnectionAllowlist, document.UrlRecord, ConnectionAllowlistDisposition.Enforce) is not null)
            {
                document.RequiredConnectionAllowlist = parameters.RequiredConnectionAllowlist;
            }
        }

        // https://w3c.github.io/webappsec-subresource-integrity/#parse-integrity-policy-headers: the integrity policies of the
        // policy container of the document (the ones of an inherited policy container are set above)
        if (parameters.PolicyContainer is null && !parameters.IsNetworkError)
        {
            document.IntegrityPolicy = IntegrityPolicy.FromHeaders(parameters.Headers, "Integrity-Policy");
            document.ReportOnlyIntegrityPolicy = IntegrityPolicy.FromHeaders(parameters.Headers, "Integrity-Policy-Report-Only");
        }

        // https://wicg.github.io/document-policy/#integration-with-html: the policies of the document, and the required
        // policy of the documents of its child navigables
        if (Options.EffectiveFeatures.DocumentPolicyEnabled && !parameters.IsNetworkError)
        {
            document.DocumentPolicy = DocumentPolicyRecord.FromHeaders(parameters.Headers, "Document-Policy");
            document.ReportOnlyDocumentPolicy = DocumentPolicyRecord.FromHeaders(parameters.Headers, "Document-Policy-Report-Only");
            document.NestedRequiredDocumentPolicy = DocumentPolicyRecord.Combine(parameters.RequiredDocumentPolicy, DocumentPolicyRecord.FromHeaders(parameters.Headers, "Require-Document-Policy"));
        }

        foreach (var (name, value) in parameters.Headers)
        {
            if (Infra.InfraAscii.EqualsIgnoreAsciiCase(name, "Document-Policy"))
            {
                document.ExpectsNoLinkedResources |= Html.Parsing.SpeculativeHtmlParser.HasExpectNoLinkedResources(value);
                document.ForceLoadAtTop |= Html.Parsing.SpeculativeHtmlParser.HasDocumentPolicyFeature(value, "force-load-at-top");
            }
        }

        document.ReadyState = DocumentReadyState.Loading;
        document.StartRenderBlockingPeriod();
        // The window of an initial about:blank document is reused by a same origin-domain document, unless the credentialless
        // attribute of the iframe changed since the initial document was created (https://wicg.github.io/anonymous-iframe/#spec-window-reuse).
        // The result of the XSLT transformation of a document replaces it in its window.
        var reusesWindow = (parameters.XsltSourceDocument is { RelevantWindow: not null } && ReferenceEquals(parameters.XsltSourceDocument, activeDocument))
            || (!switchesGroup && activeDocument is { IsInitialAboutBlank: true, IsAboutBlankLoaded: false } && Document.IsSameOriginDomain(activeDocument, document) && activeDocument.IsCredentialless == document.IsCredentialless);
        InitializeServiceWorkerClient(document, parameters.ReservedClient, reusesWindow ? activeDocument : null);
        document.EnvironmentHasStorageAccess = parameters.HasStorageAccess;

        Window window;
        if (reusesWindow)
        {
            window = activeDocument.RelevantWindow!;
        }
        else
        {
            // The agent of the origin of the document: the Origin-Agent-Cluster header of a secure context may request an
            // origin-keyed agent cluster (https://html.spec.whatwg.org/multipage/document-lifecycle.html#initialise-the-document-object)
            var requestsOriginKeyed = AgentClusterMap.RequestsOriginKeyed(parameters.Headers) && IsSecureContext(document);
            window = new Window(document, Options, EventLoop) { AgentCluster = AgentClusters.Obtain(document.Origin, requestsOriginKeyed, Group.CrossOriginIsolationMode != CrossOriginIsolationMode.None) };
        }

        // https://html.spec.whatwg.org/multipage/document-lifecycle.html#initialise-the-document-object: the load timing info
        // of the document, whose navigation start time is the time origin of the window, and its navigation timing entry
        CreateNavigationTimingEntry(document, window, parameters.Timing ?? DocumentLoadTimingInfo.CreateImmediate(EventLoop.TimeProvider.GetTimestamp()), parameters.BodySize, parameters.Status, parameters.Headers);

        // https://html.spec.whatwg.org/multipage/document-lifecycle.html#initialise-the-document-object: the reporting endpoints of the response
        window.InitializeReportingEndpoints(parameters.Headers, document.UrlRecord);

        Activate(document, window, parameters.XsltSourceDocument is not null ? NavigationHistoryBehavior.Replace : parameters.HistoryHandling, parameters.Srcdoc, parameters.TraversalEntry, parameters.RequestReferrerPolicy, parameters);

        // https://html.spec.whatwg.org/multipage/document-lifecycle.html#initialise-the-document-object: the Refresh header
        if (HeaderList.Get(parameters.Headers, "Refresh") is { } refresh)
        {
            document.RunSharedDeclarativeRefreshSteps(refresh);
        }

        // https://html.spec.whatwg.org/multipage/document-lifecycle.html#initialise-the-document-object: the preloads of the
        // early hints of the navigation, then the Link headers of the response
        // (https://html.spec.whatwg.org/multipage/document-lifecycle.html#loading-a-document)
        parameters.EarlyHints?.Commit(document);
        LinkPreload.ProcessLinkHeaders(document, parameters.Headers);

        // https://html.spec.whatwg.org/multipage/document-lifecycle.html#initialise-the-document-object: the Speculation-Rules header
        document.ProcessSpeculationRulesHeader(parameters.Headers);
        document.SupportsPrerenderingCrossOriginFrames = Html.Prerendering.HasLoadingMode(parameters.Headers, "prerender-cross-origin-frames");
    }

    /// <summary>
    /// Sets the document load timing info of a new document, the time origin of its window (the start of the navigation) and
    /// its navigation timing entry (https://w3c.github.io/navigation-timing/#dfn-create-the-navigation-timing-entry). The
    /// loader does not expose the timing of the connection: the connection is established when the request is sent.
    /// </summary>
    private static void CreateNavigationTimingEntry(Document document, Window window, DocumentLoadTimingInfo timing, ulong? bodySize, int status, IReadOnlyList<KeyValuePair<string, string>> headers)
    {
        timing.DomLoading = window.EventLoop.TimeProvider.GetTimestamp();
        document.LoadTimingInfo = timing;
        window.SetTimeOrigin(timing.NavigationStart);

        var exposesRedirects = timing.ExposesRedirects(OriginRecord.FromUrl(document.UrlRecord));
        if (!exposesRedirects)
        {
            timing.RedirectCount = 0;
        }

        var fetchStart = ToRelativeTime(timing.FetchStart);
        var isFetched = document.UrlRecord.Scheme is "http" or "https";
        var isSecure = document.UrlRecord.Scheme == "https";
        var timingInfo = new FetchTimingInfo
        {
            StartTime = 0,
            RedirectStartTime = exposesRedirects ? ToRelativeTime(timing.RedirectStart) : 0,
            RedirectEndTime = exposesRedirects ? ToRelativeTime(timing.RedirectEnd) : 0,
            PostRedirectStartTime = fetchStart,
            FinalNetworkRequestStartTime = fetchStart,
            FirstInterimNetworkResponseStartTime = timing.FirstInterimResponseStart == 0 ? 0 : Math.Min(ToRelativeTime(timing.ResponseStart), Math.Max(fetchStart, ToRelativeTime(timing.FirstInterimResponseStart))),
            FinalNetworkResponseStartTime = ToRelativeTime(timing.ResponseStart),
            FinalServiceWorkerStartTime = Math.Min(fetchStart, ToRelativeTime(timing.WorkerStart)),
            WorkerRouterEvaluationStartTime = ToRelativeTime(timing.WorkerRouterEvaluationStart),
            WorkerCacheLookupStartTime = ToRelativeTime(timing.WorkerCacheLookupStart),
            WorkerMatchedRouterSource = timing.WorkerMatchedRouterSource,
            WorkerFinalRouterSource = timing.WorkerFinalRouterSource,
            EndTime = ToRelativeTime(timing.ResponseEnd),
            FinalConnectionTimingInfo = new ConnectionTimingInfo(fetchStart, fetchStart, fetchStart, fetchStart, isSecure ? fetchStart : 0, isFetched ? "http/1.1" : "") { IsSecure = isSecure },
            TimingAllowPassed = true,
            CacheState = timing.CacheState,
        };

        var bodyInfo = new ResponseBodyInfo(ResourceTiming.GetEncodedBodySize(headers, bodySize ?? 0, timing.IsAnsweredByServiceWorker), bodySize ?? 0, ResourceTiming.MinimizeSupportedMimeType(HeaderList.ExtractMimeType(headers)));
        var entry = new PerformanceNavigationTiming(window, document.Url, timing, timingInfo, bodyInfo, status, ResourceTiming.GetContentEncoding(headers), isSecure ? PerformanceServerTiming.Parse(headers) : []);
        document.NavigationTimingEntry = entry;
        window.Performance.SetNavigationTimingEntry(entry);

        double ToRelativeTime(long timestamp) => timestamp == 0 ? 0 : Math.Max(0, window.ToRelativeHighResolutionTime(timestamp));
    }

    /// <summary>
    /// Creates the reserved client of a navigation to a URL. The document of a URL that is same origin with the initial
    /// <c>about:blank</c> document reuses its window, so its client: the reserved client has its id, as in Firefox
    /// (https://github.com/w3c/ServiceWorker/issues/1385). It is discarded by a redirect to another origin: a redirect back to
    /// the origin gets a new client.
    /// </summary>
    private ReservedClient CreateReservedClient(UrlRecord url)
    {
        var origin = url.SerializeOrigin();
        if (Document is { IsInitialAboutBlank: true, IsAboutBlankLoaded: false, Origin.IsOpaque: false } initialDocument && initialDocument.Origin.Serialize() == origin)
            return new ReservedClient(origin, initialDocument.EnvironmentId);

        return new ReservedClient(origin);
    }

    /// <summary>
    /// The environment of a new document as a service worker client (https://w3c.github.io/ServiceWorker/#control-and-use-window-client):
    /// the document of a navigation gets the id and the active service worker of its reserved client when it has its origin;
    /// an <c>about:blank</c>, <c>about:srcdoc</c> or <c>blob:</c> document is controlled by the service worker of its parent
    /// (or creator) when it has its origin. A document that reuses the window of the previous document keeps the id of its
    /// environment (https://html.spec.whatwg.org/multipage/document-lifecycle.html#initialise-the-document-object).
    /// </summary>
    private void InitializeServiceWorkerClient(Document document, ReservedClient? reservedClient, Document? documentOfReusedWindow)
    {
        if (documentOfReusedWindow is not null)
        {
            document.EnvironmentId = documentOfReusedWindow.EnvironmentId;
        }

        if (reservedClient is not null && !document.Origin.IsOpaque && reservedClient.Origin == document.Origin.Serialize())
        {
            // The id of the initial about:blank document is only the one of the documents that reuse its window (set above)
            if (!reservedClient.HasIdOfInitialDocument)
            {
                document.EnvironmentId = reservedClient.Id;
            }

            document.ActiveServiceWorker = reservedClient.ActiveServiceWorker;
            return;
        }

        if (document.UrlRecord.Scheme is "about" or "blob" && (Parent?.Document ?? Opener?.Document) is { ActiveServiceWorker: { } parentController } parentDocument && OriginRecord.IsSameOrigin(parentDocument.Origin, document.Origin))
        {
            document.ActiveServiceWorker = parentController;
        }
    }

    /// <summary>
    /// Makes a document the active document (https://html.spec.whatwg.org/multipage/browsing-the-web.html#finalize-a-cross-document-navigation):
    /// its entry is added to the session history (<see cref="AddSessionHistoryEntry"/>), or it becomes the document of the
    /// entry that a traversal or a reload loads again.
    /// </summary>
    private void Activate(Document document, Window window, NavigationHistoryBehavior historyHandling, string? srcdoc, SessionHistoryEntry? traversalEntry = null, string requestReferrerPolicy = "", DocumentParameters? parameters = null, SessionHistoryEntry? prerenderedEntry = null)
    {
        var prerenderActivation = prerenderedEntry is not null;
        var oldDocument = Document;
        var navigationType = traversalEntry is null
            ? (historyHandling == NavigationHistoryBehavior.Push ? NavigationType.Push : NavigationType.Replace)
            : (ReferenceEquals(traversalEntry, ActiveEntry) ? NavigationType.Reload : NavigationType.Traverse);

        // https://html.spec.whatwg.org/multipage/browsing-the-web.html#apply-the-history-step: whether the sticky activation is
        // carried over is decided before the displayed document is deactivated. The document state of an entry that a
        // traversal or a reload loads again is kept; a new entry gets a new document state, whose initiator origin is the one
        // of the navigation.
        var reusedTraversalEntry = traversalEntry is not null && GetSessionHistoryEntries()?.Contains(traversalEntry) == true ? traversalEntry : null;
        var stickyActivationToCarryOver = oldDocument is not null && (reusedTraversalEntry is { DocumentState: var reusedDocumentState }
            ? ShouldCarryOverStickyActivation(oldDocument, document, navigationType, reusedDocumentState.RequestInitiatorOrigin, reusedDocumentState.WasCreatedViaCrossOriginRedirects || document.WasCreatedViaCrossOriginRedirects)
            : ShouldCarryOverStickyActivation(oldDocument, document, navigationType, parameters?.InitiatorOrigin, document.WasCreatedViaCrossOriginRedirects));

        // https://html.spec.whatwg.org/multipage/browsing-the-web.html#finalize-a-cross-document-navigation, step 4 (and the
        // same step of a traversal): the target name of a top-level traversable that is not an auxiliary browsing context with
        // an opener is cleared when the origin changes. As in the browsers, the navigation away from the initial about:blank
        // document keeps it (its origin is opaque without opener, e.g. a popup opened with noopener).
        if (Parent is null && oldDocument is not null && !oldDocument.IsInitialAboutBlank && !(IsAuxiliary && Opener is not null)
            && !OriginRecord.IsSameOrigin(document.Origin, oldDocument.Origin))
        {
            Name = "";
        }

        // https://html.spec.whatwg.org/multipage/browsing-the-web.html#deactivate-a-document-for-a-cross-document-navigation:
        // the previous document and its descendants are unloaded while they are still active. An eligible document is kept
        // in the back/forward cache (its pagehide event is persisted, and its unload event is not fired).
        var keepOldDocument = false;
        _isTraversalCommitting = _isTraversalOngoing;
        if (oldDocument is not null)
        {
            FirePageSwap(oldDocument, document, historyHandling, traversalEntry);
            var blockingReasons = GetBackForwardCacheBlockingReasons(oldDocument, historyHandling, traversalEntry);
            keepOldDocument = blockingReasons.Count == 0;
            UnloadDocumentAndDescendants(oldDocument, includeInitialAboutBlank: true, persisted: keepOldDocument);
            if (keepOldDocument)
            {
                AddUnloadBlockingReasons(oldDocument, blockingReasons);
                keepOldDocument = blockingReasons.Count == 0;
            }

            // https://html.spec.whatwg.org/multipage/browsing-the-web.html#navigation-params-unload-timing: the times of the unload
            // event of the previous document are exposed to a document of the same origin, when no redirect is cross-origin. As in
            // the browsers, the initial about:blank document is not a previous document (its unload event times are 0).
            if (!oldDocument.IsInitialAboutBlank && document.LoadTimingInfo is { HasCrossOriginRedirects: false } loadTiming && oldDocument.UnloadEventTimes is { Start: not 0 } unloadTimes
                && OriginRecord.IsSameOrigin(oldDocument.Origin, document.Origin))
            {
                loadTiming.UnloadEventStart = unloadTimes.Start;
                loadTiming.UnloadEventEnd = unloadTimes.End;
            }
        }

        var isNewWindow = !ReferenceEquals(oldDocument?.RelevantWindow, window);
        var previousEntry = ActiveEntry;
        IsDelayingLoadEvents = false;
        _isTraversalOngoing = false;
        _isTraversalCommitting = false;
        window.Document = document;
        document.RelevantWindow = window;
        document.BrowsingContext = this;

        // https://fetch.spec.whatwg.org/#potentially-free-deferred-fetch-quota: a document that is same origin with its
        // container document shares its deferred-fetch quota
        DeferredFetch.PotentiallyFreeQuota(document);

        SessionHistoryEntry entry;
        if (ActiveEntry is null)
        {
            entry = new SessionHistoryEntry(document.UrlRecord, new DocumentState(document) { SrcdocResource = srcdoc, PostResource = parameters?.PostResource });
            SetInitialSessionHistoryEntry(entry);
        }
        else if (reusedTraversalEntry is not null)
        {
            // A traversal (or a reload) to an entry whose document was not kept: the entry gets the new document. The scroll
            // position of the document of a reloaded entry is saved first: the new document restores it once it is parsed.
            entry = reusedTraversalEntry;
            SavePersistedState(ActiveEntry);
            document.ScrollPositionEntryToRestore = entry;

            // The key, the id and the state of an entry whose document is now of another origin (e.g. a reload that is
            // redirected) are not exposed to this origin
            if (entry.DocumentState.Origin is { } entryOrigin && !OriginRecord.IsSameOrigin(entryOrigin, document.Origin) && !(entryOrigin.IsOpaque && document.Origin.IsOpaque))
            {
                entry.NavigationApiKey = Guid.NewGuid().ToString("D");
                entry.NavigationApiId = Guid.NewGuid().ToString("D");
                entry.NavigationApiState = null;
            }

            entry.DocumentState.Document = document;
            entry.DocumentState.Origin = document.Origin;
            SetActiveEntry(entry);

            // The child navigables of the new document take over the nested histories of the previous document, and a
            // traversal restores their entries and the state of the form controls of the document
            entry.DocumentState.NestedHistoriesToTakeOver = entry.DocumentState.NestedHistories.Count > 0 ? [.. entry.DocumentState.NestedHistories] : null;
            entry.DocumentState.RestoresNestedHistories = !ReferenceEquals(traversalEntry, previousEntry);
            document.FormControlStateToRestore = ReferenceEquals(traversalEntry, previousEntry) ? null : entry.PersistedFormControlState;
            entry.PersistedFormControlState = null;
        }
        else
        {
            // The entry of a prerendered document that is activated keeps the navigation API id and key of its entry in the
            // prerendering traversable, as it is moved to this session history (https://wicg.github.io/nav-speculation/prerendering.html#activate-a-prerendering-traversable)
            entry = new SessionHistoryEntry(document.UrlRecord, new DocumentState(document) { SrcdocResource = srcdoc, PostResource = parameters?.PostResource });
            if (prerenderedEntry is not null)
            {
                entry.NavigationApiId = prerenderedEntry.NavigationApiId;
                entry.NavigationApiKey = prerenderedEntry.NavigationApiKey;
            }

            AddSessionHistoryEntry(entry, historyHandling);
        }

        // https://wicg.github.io/scroll-to-text-fragment/#extracting-the-fragment-directive: the fragment directive of the
        // URL is the directive state of the new entry; a traversal or a reload keeps the one of its entry. The entry of a
        // prerendered document that is activated gets the directive state of the activating navigation in ActivatePrerender.
        if (traversalEntry is null)
        {
            entry.DirectiveState = new DirectiveState(parameters?.FragmentDirective);
        }

        // https://wicg.github.io/scroll-to-text-fragment/#applying-directives-to-a-document: the text directives of the entry
        // are searched once the document is parsed (see Document.FinishParsingAfterDeferredScripts). The allow text directive
        // scroll flag is not set for the traversals and the reloads: the text is highlighted, and the scroll position restored.
        if (!prerenderActivation)
        {
            document.PendingTextDirectives = entry.DirectiveState.Value is { } directiveStateValue ? TextDirectives.Parse(directiveStateValue) : null;
            var userInvolvement = parameters?.UserInvolvement ?? UserNavigationInvolvement.None;
            document.TextDirectiveUserActivation = traversalEntry is null && (userInvolvement is UserNavigationInvolvement.Activation or UserNavigationInvolvement.BrowserUI || parameters is { TextDirectiveUserActivation: true });
            document.AllowTextDirectiveScroll = traversalEntry is null && document.CheckIfTextDirectiveCanBeScrolled(parameters?.InitiatorOrigin, userInvolvement, isSameDocumentNavigation: false);
        }

        if (!ReferenceEquals(entry, traversalEntry) && parameters is not null)
        {
            entry.DocumentState.IsContainerNavigation = parameters.IsContainerNavigation;
        }

        if (requestReferrerPolicy.Length > 0)
        {
            entry.DocumentState.RequestReferrerPolicy = requestReferrerPolicy;
        }

        // https://html.spec.whatwg.org/multipage/browsing-the-web.html#attempt-to-populate-the-history-entry's-document
        if (document.WasCreatedViaCrossOriginRedirects)
        {
            entry.DocumentState.WasCreatedViaCrossOriginRedirects = true;
        }

        // The initiator origin and the referrer of the navigation are stored in the document state of a new entry: a
        // traversal that fetches the document again uses them (WPT history-traversal/document-state.https.html)
        if (!ReferenceEquals(entry, traversalEntry) && parameters is not null)
        {
            entry.DocumentState.RequestInitiatorOrigin = parameters.InitiatorOrigin;
            entry.DocumentState.RequestReferrer = parameters.Referrer;
        }

        // https://html.spec.whatwg.org/multipage/browsing-the-web.html#attempt-to-populate-the-history-entry's-document: the
        // policy container of a document whose URL requires storing the policy container in history (a local URL that is not a
        // blob: URL). The document has not been parsed yet: its policies are the ones of its navigation params.
        if (document.UrlRecord.Scheme is "about" or "data")
        {
            entry.DocumentState.HistoryPolicyContainer = PolicyContainer.Clone(document);
            if (document.UrlRecord.Scheme == "about" && parameters is not null)
            {
                entry.DocumentState.HasInitiatorOrigin = true;
                entry.DocumentState.InitiatorOriginDocument = parameters.OpaqueOrigin ? null : parameters.OriginDocument;
            }
        }
        else if (document.UrlRecord.Scheme == "blob")
        {
            entry.DocumentState.HistoryRequiredContentSecurityPolicy = parameters?.RequiredContentSecurityPolicy;
        }

        // As in Chrome, a responsively-sized iframe forgets the size of its contents when it navigates to another origin (the
        // size is kept while a same-origin document loads, until its responsive embedded sizing flag is set:
        // https://drafts.csswg.org/css-sizing-4/#responsive-iframes, WPT css/css-sizing/responsive-iframe/responsive-iframe-navigation.html)
        if (Container is HtmlIFrameElement { InternalLayoutIntrinsicSize: not null } iframe && Document is { } previous && !OriginRecord.IsSameOrigin(previous.Origin, document.Origin))
        {
            iframe.SetInternalLayoutIntrinsicSize(null);
        }

        document.LatestEntry = entry;
        Document = document;

        // The navigation is recorded in the history of the visited links (see Document.RecordVisitedLink); a traversal or a
        // reload is not a new visit, and a prerendered document is visited when it is activated
        if (traversalEntry is null && Options.VisitedLinks is not null && !Top.IsPrerendering)
        {
            document.RecordVisitedLink(document.UrlRecord, parameters?.InitiatorOrigin, parameters?.InitiatorTopLevelOrigin);
        }

        // The natural size of an embed or an object element is the one of the SVG document it displays (see ReplacedContent)
        if (Container is HtmlEmbedElement or HtmlObjectElement)
        {
            Container.NodeDocument.InvalidateLayout();
        }

        // https://html.spec.whatwg.org/multipage/browsing-the-web.html#update-document-for-history-step-application: the sticky
        // activation is carried over before the document runs scripts
        if (stickyActivationToCarryOver)
        {
            window.CarryOverStickyActivation();
        }

        // https://html.spec.whatwg.org/multipage/browsing-the-web.html#update-document-for-history-step-application, step 6.3:
        // the state of the history object of the new document (e.g. the document of an entry added by pushState() loaded again)
        if (entry.ClassicHistoryApiState is not null)
        {
            window.History.RestoreState(entry);
        }

        // https://html.spec.whatwg.org/multipage/browsing-the-web.html#update-document-for-history-step-application: the
        // navigation API entries of the new document and its activation. The navigation of the previous document no longer
        // tracks its ongoing navigation (a successful cross-document navigation does not fire navigateerror).
        if (isNewWindow && oldDocument?.RelevantWindow?.NavigationIfCreated is { } previousNavigation)
        {
            previousNavigation.ClearOngoingNavigation();
        }

        if (!document.IsInitialAboutBlank)
        {
            var navigation = window.Navigation;
            if (prerenderedEntry is not null)
            {
                navigation.UpdateEntriesForPrerenderActivation(GetSessionHistoryEntriesForNavigationApi(entry), entry, prerenderedEntry);
            }
            else
            {
                navigation.InitializeEntriesForNewDocument(GetSessionHistoryEntriesForNavigationApi(entry), entry);
            }

            navigation.UpdateActivation(previousEntry, navigationType, document, prerenderActivation);
        }

        if (oldDocument is not null)
        {
            if (keepOldDocument && IsDocumentInSessionHistory(oldDocument))
            {
                StoreInBackForwardCache(oldDocument);
            }
            else
            {
                DestroyDocument(oldDocument);
            }
        }

        // https://html.spec.whatwg.org/multipage/document-lifecycle.html#initialise-the-document-object: the initial visibility
        // state of the document is the system visibility state of the traversable ("hidden" for a prerendering traversable).
        // A prerendered document that is activated gets the state of this navigable once it is active (see ActivatePrerender).
        if (!prerenderActivation)
        {
            document.InitializeVisibilityState(IsVisible);

            // https://w3c.github.io/ServiceWorker/#dfn-service-worker-client: the window of the document is a service worker client
            ServiceWorkerRegistry.OnEnvironmentCreated(window, ClientType.Window);
        }

        // The prerender record is completed once the prerendering traversable has its document
        if (Parent is null && IsPrerendering && !document.IsInitialAboutBlank && PrerenderRecord is { State: Html.PrefetchState.Ongoing } prerenderRecord)
        {
            prerenderRecord.SetState(Html.PrefetchState.Completed);
        }

        if (Options.ScriptEngine is { } engine)
        {
            if (isNewWindow && !prerenderActivation)
            {
                engine.CreateRealm(window);
            }

            engine.OnDocumentActivated(document);
        }

        DocumentActivated?.Invoke(document);
        if (!document.IsInitialAboutBlank)
        {
            Options.DocumentActivated?.Invoke(CallbackContext.For(this), document);
        }

        // https://html.spec.whatwg.org/multipage/dom.html#reveal: the document of a navigation with a view transition is revealed
        // at its first rendering opportunity (the other documents are revealed when the pagereveal event is observed)
        if (document.InboundViewTransitionParams is not null)
        {
            EventLoop.RequestReveal(document);
        }
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/browsing-the-web.html#apply-the-history-step: whether the sticky activation of the
    /// displayed document is carried over to the document that a cross-document navigation, reload or traversal reaches. The
    /// documents are same origin, the target document was not created via cross-origin redirects, and the navigation is a
    /// reload, or the document state of the target entry has a same-origin initiator and was not created via cross-origin
    /// redirects (a cross-origin document cannot give the activation by initiating the navigation, or by redirecting to it).
    /// </summary>
    /// <param name="displayedDocument">The document that the navigation replaces.</param>
    /// <param name="targetDocument">The document of the target entry.</param>
    /// <param name="navigationType">The type of the navigation.</param>
    /// <param name="initiatorOrigin">The initiator origin of the document state of the target entry, or null.</param>
    /// <param name="documentStateWasCreatedViaCrossOriginRedirects">The "was created via cross-origin redirects" of the document state of the target entry.</param>
    private static bool ShouldCarryOverStickyActivation(Document displayedDocument, Document targetDocument, NavigationType navigationType, OriginRecord? initiatorOrigin, bool documentStateWasCreatedViaCrossOriginRedirects)
    {
        if (displayedDocument.RelevantWindow is not { HasStickyActivation: true })
            return false;

        if (!OriginRecord.IsSameOrigin(displayedDocument.Origin, targetDocument.Origin) || targetDocument.WasCreatedViaCrossOriginRedirects)
            return false;

        return navigationType == NavigationType.Reload
            || (initiatorOrigin is not null && OriginRecord.IsSameOrigin(initiatorOrigin, targetDocument.Origin) && !documentStateWasCreatedViaCrossOriginRedirects);
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/browsing-the-web.html#create-navigation-params-by-fetching: whether a redirect of
    /// the URLs of a navigation goes to another origin.
    /// </summary>
    private static bool HasCrossOriginRedirects(IReadOnlyList<UrlRecord> urls)
    {
        for (var i = 1; i < urls.Count; i++)
        {
            if (!OriginRecord.IsSameOrigin(OriginRecord.FromUrl(urls[i - 1]), OriginRecord.FromUrl(urls[i])))
                return true;
        }

        return false;
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/browsing-the-web.html#deactivate-a-document-for-a-cross-document-navigation: fires
    /// the <c>pageswap</c> event at the window of the document that is replaced (https://html.spec.whatwg.org/multipage/nav-history-apis.html#fire-the-pageswap-event),
    /// with the activation of the navigation when the new document has the same origin, and with the outbound view transition
    /// when the navigation can trigger a cross-document view transition
    /// (https://drafts.csswg.org/css-view-transitions-2/#navigation-can-trigger-a-cross-document-view-transition: the old
    /// document opts in with <c>@view-transition { navigation: auto }</c>, the navigation is not a reload, the documents have
    /// the same origin and the new one was not created via cross-origin redirects). The old state is then captured, and given to the new document (its inbound view transition params).
    /// </summary>
    private void FirePageSwap(Document oldDocument, Document newDocument, NavigationHistoryBehavior historyHandling, SessionHistoryEntry? traversalEntry)
    {
        if (oldDocument.IsUnloaded || oldDocument.RelevantWindow is not { } oldWindow || !ReferenceEquals(oldWindow.Document, oldDocument))
            return;

        var navigationType = traversalEntry is null
            ? (historyHandling == NavigationHistoryBehavior.Push ? NavigationType.Push : NavigationType.Replace)
            : (ReferenceEquals(traversalEntry, ActiveEntry) ? NavigationType.Reload : NavigationType.Traverse);
        var sameOrigin = OriginRecord.IsSameOrigin(oldDocument.Origin, newDocument.Origin);

        // (a document restored from the session history has a latest entry)
        var createdViaCrossOriginRedirects = newDocument.LoadTimingInfo is { HasCrossOriginRedirects: true } && newDocument.LatestEntry is null;

        ViewTransition? transition = null;
        if (sameOrigin && !createdViaCrossOriginRedirects && navigationType != NavigationType.Reload)
        {
            transition = oldDocument.SetupOutboundViewTransition();
        }

        // Nothing observes the event (and there is no transition to capture): the activation is not created
        if (transition is null && !oldWindow.HasEventListener("pageswap"))
            return;

        // https://html.spec.whatwg.org/multipage/browsing-the-web.html#fire-the-pageswap-event: no activation for a new document
        // that was created via cross-origin redirects
        NavigationActivation? activation = null;
        if (sameOrigin && !createdViaCrossOriginRedirects && Options.EffectiveFeatures.NavigationApiEnabled)
        {
            var navigation = oldWindow.Navigation;
            var destinationEntry = navigationType switch
            {
                NavigationType.Reload => navigation.CurrentEntryInternal,
                NavigationType.Traverse => navigation.FindEntry(traversalEntry!),
                _ => new NavigationHistoryEntry(navigation, new SessionHistoryEntry(newDocument.UrlRecord, new DocumentState(newDocument))),
            };
            activation = new NavigationActivation { From = navigation.CurrentEntryInternal, Entry = destinationEntry, NavigationType = navigationType };
        }

        var start = EventLoop.TimeProvider.GetTimestamp();
        using (oldWindow.ScriptEngine?.PrepareToRunScript(oldWindow))
        {
            oldWindow.FireEvent(new PageSwapEvent("pageswap", new PageSwapEventInit { Activation = activation, ViewTransition = transition }));
        }

        // "To skip a transition after a timeout": a navigation delayed for too long by the pageswap event has no transition
        if (transition is not null && EventLoop.TimeProvider.GetElapsedTime(start) > ViewTransition.UpdateCallbackTimeout)
        {
            transition.SkipOutbound(new DomException("The pageswap event delayed the navigation for too long.", "TimeoutError"));
        }

        if (transition is not null && !IsDestroyed)
        {
            // https://drafts.csswg.org/css-view-transitions-2/#setup-cross-document-view-transition: the old state is captured by
            // the next rendering update of the old document, which runs the animation frame callbacks first (e.g. the ones that
            // the pageswap listeners requested)
            if (transition.Phase == ViewTransitionPhase.PendingCapture)
            {
                oldWindow.RunAnimationFrameCallbacks(EventLoop.TimeProvider.GetTimestamp());
            }

            newDocument.InboundViewTransitionParams = oldDocument.CaptureOutboundViewTransition(transition);
        }
    }

    /// <summary>Called when a document becomes the active document of the browsing context (e.g. the end of a navigation).</summary>
    internal Action<Document>? DocumentActivated { get; set; }

    /// <summary>Called when a navigation ends without creating a document (e.g. a URL handed off to external software, a 204 response): the active document stays.</summary>
    internal Action? NavigationEndedWithoutDocument { get; set; }

    /// <summary>
    /// Unloads the active document (https://html.spec.whatwg.org/multipage/document-lifecycle.html#unload-a-document) and
    /// destroys it (the traversable is closed).
    /// </summary>
    private static void UnloadAndDestroy(Document document)
    {
        UnloadDocumentAndDescendants(document, includeInitialAboutBlank: true);
        DestroyDocument(document);
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/document-lifecycle.html#unload-a-document-and-its-descendants: the documents of
    /// the child navigables are unloaded first, then the pagehide and unload events are fired at the window of the document.
    /// </summary>
    /// <param name="document">The document to unload.</param>
    /// <param name="includeInitialAboutBlank">
    /// Whether <paramref name="document"/> is unloaded when it is an initial about:blank document. As in the browsers, a
    /// navigation unloads it (before the new document reuses its window, if it does), and so does the closing of its
    /// top-level traversable: the pagehide and unload events are fired at it (its page showing flag is not set, so the
    /// specification fires no pagehide). The initial about:blank documents of the descendant navigables are always unloaded,
    /// as in the browsers (e.g. <c>visibilitychange</c> is fired at the empty frames of a removed frame). The removal of a
    /// container does not unload it (see <see cref="UnloadRemovedChildNavigables"/>).
    /// </param>
    /// <param name="persisted">
    /// Whether the documents are kept in the back/forward cache ("intend to keep in bfcache", their salvageable state): the
    /// <c>pagehide</c> event is fired with <c>persisted</c> set to true, the <c>unload</c> event is not fired, and the
    /// unloading document cleanup steps of an unsalvageable document (e.g. closing the event sources) do not run.
    /// </param>
    private static void UnloadDocumentAndDescendants(Document document, bool includeInitialAboutBlank = false, bool persisted = false)
    {
        if (document.IsUnloaded)
            return;

        if (document.ChildNavigables is { Count: > 0 } children)
        {
            // As in the browsers, document.open() is also ignored on the document while the documents of its descendant
            // navigables are unloaded
            document.UnloadCounter++;
            try
            {
                foreach (var child in children.ToArray())
                {
                    if (!child.IsDestroyed)
                    {
                        UnloadDocumentAndDescendants(child.Document, includeInitialAboutBlank: true, persisted);
                    }
                }
            }
            finally
            {
                document.UnloadCounter--;
            }
        }

        if ((includeInitialAboutBlank || !document.IsInitialAboutBlank) && document.RelevantWindow is { } oldWindow && ReferenceEquals(oldWindow.Document, document))
        {
            document.IsUnloaded = true;

            // document.open() and document.write() are ignored by the pagehide, visibilitychange and unload event handlers (the
            // unload counter), and window.open() opens nothing (the termination nesting level)
            document.UnloadCounter++;
            oldWindow.EventLoop.TerminationNestingLevel++;
            try
            {
                if (document.PageShowing || document.IsInitialAboutBlank)
                {
                    document.PageShowing = false;
                    oldWindow.FireLegacyTargetOverrideEvent(new PageTransitionEvent("pagehide", new PageTransitionEventInit { Persisted = persisted, Bubbles = true, Cancelable = true }));
                }

                // https://html.spec.whatwg.org/multipage/document-lifecycle.html#unload-a-document, step 7
                document.UpdateVisibilityState(visible: false);

                // https://wicg.github.io/page-lifecycle/#bfcache-changes: a document that enters the back/forward cache is frozen
                if (persisted)
                {
                    document.ChangeFrozenness(frozen: true);
                }

                // The "unload" policy-controlled feature (https://github.com/fergald/docs/blob/master/explainers/permissions-policy-unload.md,
                // implemented by Chromium): the unload event is not fired at a document whose permissions policy disables it.
                // The unload event of a salvageable document (kept in the back/forward cache) is not fired.
                var unloadEventStart = oldWindow.EventLoop.TimeProvider.GetTimestamp();
                if (!persisted && PermissionsPolicyAlgorithms.IsFeatureEnabled(PolicyControlledFeature.Unload, document, document.Origin, report: oldWindow.HasEventListener("unload")))
                {
                    oldWindow.FireLegacyTargetOverrideEvent(new Event("unload"));
                }

                document.UnloadEventTimes = (unloadEventStart, oldWindow.EventLoop.TimeProvider.GetTimestamp());
            }
            finally
            {
                oldWindow.EventLoop.TerminationNestingLevel--;
                document.UnloadCounter--;
            }

            // https://html.spec.whatwg.org/multipage/document-lifecycle.html#unloading-document-cleanup-steps: the WebSockets of the window disappear,
            // and its event sources are forcibly closed
            // (https://fullscreen.spec.whatwg.org/#unloading-document-cleanup-steps: the document fully exits fullscreen; the
            // pointer lock of one of its elements is exited; https://w3c.github.io/web-locks/#lock-termination: its locks are
            // released and its lock requests are aborted)
            // (https://w3c.github.io/picture-in-picture/#exit-pip: its video leaves Picture-in-Picture)
            FullscreenModel.FullyExit(document);
            PictureInPictureModel.OnDocumentUnloaded(document);
            PointerLockModel.OnDocumentUnloaded(document);
            ReleaseDeviceLocks(document);
            ModelContext.RunUnloadingDocumentCleanupSteps(document);
            PaymentRequest.RunUnloadingDocumentCleanupSteps(document);
            StopSpeech(document);

            // The prompts of the user agent that the document shows are closed, including when it enters the back/forward
            // cache: a pending request cannot be answered after the document is restored
            document.ClosePrompts();
            if (persisted)
                return;

            WebLocks.OnEnvironmentDiscarded(oldWindow);
            oldWindow.ReleaseFileSystemResources();
            WebSocket.MakeDisappear(oldWindow);
            WebTransportHostSession.MakeDisappear(oldWindow, cleanUpScriptObjects: true);
            RtcPeerConnection.CloseConnections(oldWindow);
            EventSource.ForciblyClose(oldWindow);
            IdbFactory.CloseConnections(oldWindow);
        }
    }

    /// <summary>
    /// The document is no longer fully active: its wake locks are released (https://w3c.github.io/screen-wake-lock/#handling-document-loss-of-full-activity),
    /// its keyboard is unlocked (https://wicg.github.io/keyboard-lock/#h-keyboard-unlock), its sensor objects are disconnected
    /// from the sensors of the device, and the data collection of its pressure observers stops
    /// (https://w3c.github.io/compute-pressure/#handling-change-of-fully-active-status).
    /// </summary>
    private static void ReleaseDeviceLocks(Document document)
    {
        // https://w3c.github.io/screen-orientation/#handling-unloading-documents: the lock request is aborted, and the screen
        // of a top-level document is unlocked
        ScreenOrientationModel.OnDocumentUnloaded(document);
        if (document.RelevantWindow is { } window && ReferenceEquals(window.Document, document))
        {
            if (window.NavigatorOrNull is { } navigator)
            {
                navigator.WakeLockOrNull?.OnDocumentInactive();
                navigator.KeyboardOrNull?.OnDocumentUnloaded();

                // https://w3c.github.io/mediacapture-main/#life-cycle-and-media-flow: the capture of the devices stops
                navigator.MediaDevicesOrNull?.OnDocumentUnloaded();
            }

            PressureObserverRegistry.OnUnloaded(window);

            // The sessions of the USB devices of the window end
            window.CloseUsbDevices();

            // The serial ports, the HID devices and the MIDI ports of the window are closed
            window.CloseSerialPorts();
            window.CloseHidDevices();
            window.LoseGpuDevices();
            window.CloseMidiPorts();

            // The other side of the presentation connections of the window is told that the document went away
            window.ClosePresentationConnections();

            // The Bluetooth devices of the window are disconnected
            window.CloseBluetoothDevices();
        }

        // The sensor objects are disconnected from the sensors of the device
        if (document.RelevantWindow is { SensorsOrNull: { } sensors } sensorsWindow && ReferenceEquals(sensorsWindow.Document, document))
        {
            sensors.OnDocumentUnloaded();
        }
    }

    /// <summary>
    /// Stops the speech of the window of a document that is no longer fully active: its utterances are canceled and its
    /// recognitions are aborted (https://webaudio.github.io/web-speech-api/#speechsynthesis, the host stops speaking and listening).
    /// </summary>
    private static void StopSpeech(Document document)
    {
        if (document.RelevantWindow is { } window && ReferenceEquals(window.Document, document))
        {
            window.StopSpeech();
        }
    }

    /// <summary>https://html.spec.whatwg.org/multipage/document-lifecycle.html#destroy-a-document-and-its-descendants</summary>
    private static void DestroyDocument(Document document)
    {
        // https://webmachinelearning.github.io/webmcp/#unloading-document-cleanup-steps (the documents that are destroyed without being unloaded, e.g. an initial about:blank document)
        ModelContext.RunUnloadingDocumentCleanupSteps(document);
        PaymentRequest.RunUnloadingDocumentCleanupSteps(document);
        PictureInPictureModel.OnDocumentUnloaded(document);
        StopSpeech(document);

        // The pointer lock of an element of the document is exited (https://w3c.github.io/pointerlock/#requirements), and
        // the locks of its window are released (https://w3c.github.io/web-locks/#lock-termination)
        PointerLockModel.OnDocumentUnloaded(document);
        ReleaseDeviceLocks(document);
        if (document.RelevantWindow is { } destroyedWindow && ReferenceEquals(destroyedWindow.Document, document))
        {
            WebLocks.OnEnvironmentDiscarded(destroyedWindow);
            destroyedWindow.ReleaseFileSystemResources();

            // The key sessions of the document are closed: the persistent licenses they loaded can be loaded again
            MediaKeySession.CloseSessionsOfDestroyedDocument(destroyedWindow);
        }
        if (document.ChildNavigables is { } children)
        {
            foreach (var child in children.ToArray())
            {
                if (child.Container is { } container)
                {
                    NavigableContainers.SetContentNavigable(container, null);
                }

                child.DestroyDocuments();
            }

            children.Clear();
        }

        // The HTML streamed into the nodes of the document: the scripts are not notified when the whole page is disposed
        document.OnDestroyed(notifyScripts: document.BrowsingContext is { Top.IsDestroyed: false });

        // The navigational prefetches and the prerendering navigables of the speculation rules of the document
        Html.NavigationalPrefetch.DiscardAll(document);

        // A traversal to an entry of a destroyed document loads it again, and restores the state of its form controls
        // (https://html.spec.whatwg.org/multipage/browsing-the-web.html#persisted-user-state-restoration)
        if (document.LatestEntry is { DocumentState: { } documentState } latestEntry && ReferenceEquals(documentState.Document, document))
        {
            documentState.Document = null;
            documentState.DocumentReferrerPolicy = document.ReferrerPolicy;
            latestEntry.PersistedFormControlState = FormControlState.Save(document);
        }

        // https://fetch.spec.whatwg.org/#concept-fetch-group-terminate: the fetches of the document are terminated, and its
        // deferred fetches are processed
        document.FetchGroup.OnDocumentDestroyed();
        DeferredFetch.ProcessAll(document);

        // The media elements of a document that is no longer fully active stop playing: their players are released
        if (document.MediaElementsWithPlayer is { Count: > 0 } mediaElements)
        {
            foreach (var mediaElement in mediaElements.ToArray())
            {
                mediaElement.OnDocumentDestroyed();
            }
        }

        // https://w3c.github.io/ServiceWorker/#on-client-unload-algorithm: the document is no longer a service worker client
        ServiceWorkerRegistry.OnEnvironmentDiscarded(document);

        // https://html.spec.whatwg.org/multipage/workers.html#the-worker's-lifetime: the dedicated workers of the window of
        // the document are terminated (their owner set is empty)
        if (document.RelevantWindow is { } window && ReferenceEquals(window.Document, document))
        {
            window.TerminateWorkers();
            window.ReleaseMediaCodecs();
        }

        // https://html.spec.whatwg.org/multipage/worklets.html#worklets-lifetime: the global scopes of the worklets of the
        // document are terminated
        document.TerminateWorklets();

        // The realtime audio contexts of the document are closed
        document.CloseAudioContexts();

        // The prompts of the user agent that the document shows are closed (e.g. a pending digital credential request is aborted)
        document.ClosePrompts();

        // https://w3c.github.io/FileAPI/#lifeTime: the blob URLs created by the document are revoked
        document.BrowsingContext?.BlobUrls.RemoveEntries(document);

        // The broadcast channels of the window of the document can no longer receive messages
        if (document.RelevantWindow is { } documentWindow && ReferenceEquals(documentWindow.Document, document))
        {
            BroadcastChannel.RemoveChannels(documentWindow);
            WebSocket.MakeDisappear(documentWindow);

            // The unloading of the document cleaned up the WebTransport objects; a document destroyed without being
            // unloaded (its browsing context is disposed) may not run scripts anymore
            WebTransportHostSession.MakeDisappear(documentWindow, cleanUpScriptObjects: false);
            RtcPeerConnection.CloseConnections(documentWindow);
            EventSource.ForciblyClose(documentWindow);
            IdbFactory.CloseConnections(documentWindow);
        }

        // The WindowProxy of the browsing context keeps the window of its last active document (e.g. the contentWindow of a removed iframe)
        if (document.BrowsingContext is { } browsingContext && ReferenceEquals(browsingContext.Document, document)
            && document.RelevantWindow is { } activeWindow && ReferenceEquals(activeWindow.Document, document))
        {
            activeWindow.DiscardedBrowsingContext = browsingContext.ActiveBrowsingContext;
        }

        // The script engine no longer keeps the realm of the window alive (e.g. the window of a document replaced by a
        // navigation, or evicted from the back/forward cache): it is collected once the scripts of the other realms no longer
        // reference its objects. The realm of the active document is destroyed with its browsing context (DestroyDocuments).
        if (document.BrowsingContext is { } context && !ReferenceEquals(context.Document, document)
            && document.RelevantWindow is { } realmWindow && ReferenceEquals(realmWindow.Document, document))
        {
            context.Options.ScriptEngine?.DestroyRealm(realmWindow);
        }

        // The WindowProxy of the browsing context still stands for the window of a document replaced by a navigation (e.g.
        // the source of a message event kept by a script): its internal methods check the access to the active window
        if (document.BrowsingContext is { } formerContext && document.RelevantWindow is { } formerWindow && ReferenceEquals(formerWindow.Document, document))
        {
            formerWindow.FormerBrowsingContext ??= formerContext.ActiveBrowsingContext;
        }

        document.BrowsingContext = null;
    }

    /// <summary>Destroys the documents of this browsing context.</summary>
    private void DestroyDocuments()
    {
        // https://html.spec.whatwg.org/multipage/document-sequences.html#destroy-a-child-navigable, step 4
        if (Parent is not null)
        {
            Document.RelevantWindow?.NavigationIfCreated?.InformAboutChildNavigableDestruction();
        }

        IsDestroyed = true;
        CancelOngoingNavigation();
        IsDelayingLoadEvents = false;
        ClearBackForwardCache();
        var window = Document.RelevantWindow;
        DestroyDocument(Document);
        if (window is not null)
        {
            SharedWorkerManager.RemoveOwner(window);
            Options.ScriptEngine?.DestroyRealm(window);
        }

        CancelRequests();
        Options.BrowsingContextDestroyed?.Invoke(CallbackContext.For(this));
    }

    /// <summary>Cancels the requests of the page of a destroyed top-level browsing context that are not finished (e.g. a subresource whose body never ends).</summary>
    private void CancelRequests()
    {
        if (Parent is null)
        {
            _disposal.Cancel();
        }
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/document-sequences.html#create-a-new-child-navigable. As in the browsers, which
    /// limit the number and the depth of the frames, no navigable is created when the parent has <see cref="MaxNestingDepth"/>
    /// ancestors: the initial about:blank documents could nest navigables endlessly, and the walks of the ancestors or of the
    /// descendants of a navigable recurse once per level. No navigable is created either when the top-level traversable
    /// already has <see cref="MaxDescendantNavigables"/> descendant navigables.
    /// </summary>
    /// <returns>Whether the navigable is created.</returns>
    internal static bool CreateChildNavigable(Element element)
    {
        var parentDocument = element.NodeDocument;
        var parent = parentDocument.BrowsingContext!;
        if (parent.GetNestingDepth() >= MaxNestingDepth || HasMaxDescendantNavigables(parent.Top))
            return false;

        var navigable = new BrowsingContext(parent.Options, parent, element, groupOwner: null, creator: null, name: "");
        if (!navigable.TryTakeOverNestedHistory())
        {
            navigable.AddChildNavigableHistory();
        }

        NavigableContainers.SetContentNavigable(element, navigable);
        (parentDocument.ChildNavigables ??= []).Add(navigable);
        parent.Options.ScriptEngine?.OnChildNavigablesChanged(parent.Window);
        parent.Options.BrowsingContextCreated?.Invoke(CallbackContext.For(navigable));
        return true;
    }

    /// <summary>
    /// Unloads the documents of the child navigables whose container is a shadow-including inclusive descendant of
    /// <paramref name="node"/> (or a descendant when <paramref name="descendantsOnly"/> is true), before the node is removed:
    /// the HTML Standard destroys the child navigable of a removed container without unloading its document
    /// (https://html.spec.whatwg.org/multipage/document-sequences.html#destroy-a-child-navigable), but the browsers fire the
    /// pagehide and unload events before they remove the node, so the event handlers may change the tree (the callers check
    /// the tree again). The initial about:blank documents are not unloaded, as tested by WPT
    /// dom/nodes/insertion-removing-steps/insertion-removing-steps-iframe.window.js (WPT
    /// html/syntax/parsing/adoption-agency-reparenting-pagehide.tentative.html expects the opposite).
    /// </summary>
    internal static void UnloadRemovedChildNavigables(Node node, bool descendantsOnly = false)
    {
        if (node.NodeDocument.ChildNavigables is not { Count: > 0 } navigables || !node.IsConnected)
            return;

        foreach (var navigable in navigables.ToArray())
        {
            if (!navigable.IsDestroyed && navigable.Container is { } container && node.IsShadowIncludingInclusiveAncestorOf(container) && !(descendantsOnly && ReferenceEquals(container, node)))
            {
                UnloadDocumentAndDescendants(navigable.Document);

                // As in Chromium, the ongoing navigation of the removed navigable is aborted while the container is still in the
                // document: the listeners of its navigateerror event may change the tree too
                navigable.Document.RelevantWindow?.NavigationIfCreated?.InformAboutChildNavigableDestruction();
            }
        }
    }

    /// <summary>
    /// Unloads the documents of the child navigables of a subtree that is being removed (see <see cref="UnloadRemovedChildNavigables"/>).
    /// The event handlers can move nodes into the subtree meanwhile (see <see cref="IsInDisconnectingSubtree"/>).
    /// </summary>
    internal static void UnloadChildNavigablesOfRemovedSubtree(Node node, bool descendantsOnly = false)
    {
        var document = node.NodeDocument;
        if (document.ChildNavigables is not { Count: > 0 } || !node.IsConnected)
            return;

        var disconnectingSubtrees = document.DisconnectingSubtrees ??= [];
        disconnectingSubtrees.Add(node);
        try
        {
            UnloadRemovedChildNavigables(node, descendantsOnly);
        }
        finally
        {
            disconnectingSubtrees.RemoveAt(disconnectingSubtrees.Count - 1);
        }
    }

    /// <summary>Whether a child inserted into <paramref name="parent"/> is in a subtree whose child navigables are being unloaded because it is about to be removed.</summary>
    internal static bool IsInDisconnectingSubtree(Node parent)
    {
        if (parent.NodeDocument.DisconnectingSubtrees is not { Count: > 0 } disconnectingSubtrees)
            return false;

        foreach (var node in disconnectingSubtrees)
        {
            if (node.IsShadowIncludingInclusiveAncestorOf(parent))
                return true;
        }

        return false;
    }

    /// <summary>https://html.spec.whatwg.org/multipage/document-sequences.html#destroy-a-child-navigable</summary>
    internal static void DestroyChildNavigable(Element container)
    {
        if (NavigableContainers.GetContentNavigable(container) is not { } navigable)
            return;

        NavigableContainers.SetContentNavigable(container, null);
        navigable.DestroyDocuments();
        navigable.RemoveChildNavigableHistory();
        var parentDocument = navigable.Parent?.Document;
        parentDocument?.ChildNavigables?.Remove(navigable);
        if (navigable.Parent is { Options.ScriptEngine: { } engine } parent)
        {
            engine.OnChildNavigablesChanged(parent.Window);
        }

        // The navigable no longer delays the load event of the parent document
        parentDocument?.TryQueueLoadEvent();
    }

    /// <summary>
    /// Discards a top-level browsing context: destroys its documents and the nested browsing contexts
    /// (https://html.spec.whatwg.org/multipage/document-sequences.html#destroy-a-top-level-traversable), aborts the
    /// ongoing navigations, and disposes the event loop: the pending tasks, microtasks and timers are discarded, and the
    /// ones queued afterwards are ignored. No event is fired (use <see cref="Window.Close"/> to unload the document first).
    /// </summary>
    /// <exception cref="InvalidOperationException">The browsing context is a nested browsing context: it is destroyed when its container element is removed.</exception>
    /// <remarks>The auxiliary browsing contexts of the group are discarded too. Disposing an auxiliary browsing context only discards it.</remarks>
    public void Dispose()
    {
        if (Parent is not null)
            throw new InvalidOperationException("A nested browsing context is destroyed when its container element is removed from the document");

        Options.LocalStorage?.RemoveBrowsingContext(this);

        if (_auxiliaryBrowsingContexts is { } auxiliaries)
        {
            foreach (var auxiliary in auxiliaries.ToArray())
            {
                if (!auxiliary.IsDestroyed)
                {
                    auxiliary.DestroyDocuments();
                }
            }

            auxiliaries.Clear();
        }

        if (!IsDestroyed)
        {
            DestroyDocuments();
        }

        if (_groupOwner is { } owner)
        {
            owner._auxiliaryBrowsingContexts?.Remove(this);
            return;
        }

        EventLoop.Dispose();
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/document-sequences.html#close-a-top-level-traversable: fires beforeunload at
    /// the documents of the traversable (there is no prompt: the unloading is never canceled), then unloads and destroys them.
    /// </summary>
    internal void Close()
    {
        if (IsDestroyed)
            return;

        // https://wicg.github.io/document-picture-in-picture/#close-window: the unloading of a Picture-in-Picture window cannot be canceled
        if (!IsDocumentPictureInPicture && FireBeforeUnload())
            return;

        Destroy();
    }

    /// <summary>
    /// Closes a top-level browsing context as the user closes the tab of a browser
    /// (https://html.spec.whatwg.org/multipage/document-sequences.html#close-a-top-level-traversable): the <c>beforeunload</c> event
    /// is fired (when <paramref name="runBeforeUnload"/> is true; the user can cancel the closing, see
    /// <see cref="BrowsingContextOptions.UserPromptHandler"/>), then the documents are unloaded (<c>pagehide</c> and <c>unload</c>)
    /// and destroyed (<see cref="BrowsingContextOptions.BrowsingContextDestroyed"/> is invoked). Unlike <see cref="Dispose"/>, the
    /// event loop of the browsing context group is not disposed: the other top-level browsing contexts of the group (the
    /// auxiliary browsing contexts) keep running.
    /// </summary>
    /// <param name="runBeforeUnload">Whether the <c>beforeunload</c> event is fired first.</param>
    /// <returns>False when the user canceled the closing, else true.</returns>
    /// <exception cref="InvalidOperationException">The browsing context is a nested browsing context.</exception>
    public bool TryClose(bool runBeforeUnload = false)
    {
        if (Parent is not null)
            throw new InvalidOperationException("A nested browsing context is destroyed when its container element is removed from the document");

        if (IsDestroyed)
            return true;

        if (runBeforeUnload && FireBeforeUnload())
            return false;

        Destroy();
        return true;
    }

    /// <summary>Destroys a top-level browsing context (https://html.spec.whatwg.org/multipage/document-sequences.html#destroy-a-top-level-traversable).</summary>
    internal void Destroy()
    {
        if (IsDestroyed)
            return;

        var window = Document.RelevantWindow;

        // https://wicg.github.io/document-picture-in-picture/#close-on-destroy: the Picture-in-Picture window of the window is closed
        DocumentPictureInPictureModel.OnDestroyed(this);
        ClearBackForwardCache();
        UnloadAndDestroy(Document);
        IsDestroyed = true;
        OnDocumentPictureInPictureWindowDestroyed();
        _groupOwner?._auxiliaryBrowsingContexts?.Remove(this);

        // The window of the opener (else the first window of the group) is the active window again
        if (_hasSystemFocus && _groupOwner is { } groupOwner)
        {
            _hasSystemFocus = false;
            var next = Opener?.Top is { IsDestroyed: false } opener ? opener : groupOwner;
            if (!next.IsDestroyed)
            {
                next.SetSystemFocus(true);
            }
        }
        if (window is not null)
        {
            SharedWorkerManager.RemoveOwner(window);
            Options.ScriptEngine?.DestroyRealm(window);
        }

        CancelRequests();
        IdentityProviderDialogs.NotifyDestroyed(this);
        Options.BrowsingContextDestroyed?.Invoke(CallbackContext.For(this));
    }

    /// <summary>The number of times the loading was stopped (window.stop()): a planned navigation of a form is canceled by a stop (https://github.com/whatwg/html/issues/3730).</summary>
    internal int StopCount { get; private set; }

    /// <summary>https://html.spec.whatwg.org/multipage/document-lifecycle.html#nav-stop</summary>
    internal void StopLoading()
    {
        StopCount++;
        AbandonOngoingTraversal();
        CancelOngoingNavigation();
        Document.EndNavigationTelemetry(WebPlatformTelemetry.NavigationOutcomeAborted);
        Document.AbortDocumentAndDescendants();
        Document.SuppressLoadEventOfDocumentAndDescendants();
        if (IsDelayingLoadEvents)
        {
            IsDelayingLoadEvents = false;
            Parent?.Document.TryQueueLoadEvent();
        }
    }

    /// <summary>
    /// Reloads the active document, as the reload button of a browser
    /// (https://html.spec.whatwg.org/multipage/browsing-the-web.html#reload, with the "browser UI" user navigation involvement:
    /// the <c>navigate</c> event of the navigation API cannot cancel it). The document is loaded again by
    /// <see cref="BrowsingContextOptions.DocumentLoader"/>, from a task of the event loop.
    /// </summary>
    public void Reload() => ReloadNavigable(userInvolvement: UserNavigationInvolvement.BrowserUI);

    /// <summary>https://html.spec.whatwg.org/multipage/browsing-the-web.html#reload</summary>
    /// <param name="navigationApiState">The navigation API state of the entry (<c>navigation.reload()</c>), or null.</param>
    /// <param name="apiMethodTracker">The navigation API method tracker of <c>navigation.reload()</c>, or null.</param>
    /// <param name="userInvolvement">The user navigation involvement.</param>
    /// <param name="keepReferrer">
    /// Whether the request sends the referrer of the document state (the one of the request that first fetched the document),
    /// as the reload of the specification, or the URL of the document, as the browsers do for a declarative refresh to the
    /// URL of the document (WPT html/semantics/document-metadata/the-meta-element/pragma-directives/attr-meta-http-equiv-refresh).
    /// </param>
    /// <returns>The identifier of the navigation that started, or 0 when none started (see <see cref="OngoingNavigationId"/>).</returns>
    internal int ReloadNavigable(NavigationApiStateValue? navigationApiState = null, NavigationApiMethodTracker? apiMethodTracker = null, UserNavigationInvolvement userInvolvement = UserNavigationInvolvement.None, bool keepReferrer = true)
    {
        if (Document.UnloadCounter > 0)
            return 0;

        // The navigate event of the reload, which can cancel or intercept it
        var entry = ActiveEntry;
        if (userInvolvement != UserNavigationInvolvement.BrowserUI && Document.RelevantWindow is { } window)
        {
            var destinationNavigationApiState = navigationApiState is null ? entry.NavigationApiState : navigationApiState.Value;
            if (!window.Navigation.FirePushReplaceReloadNavigateEvent(NavigationType.Reload, entry.Url, isSameDocument: false, userInvolvement, navigationApiState: destinationNavigationApiState, apiMethodTracker: apiMethodTracker))
                return 0;

            if (IsDestroyed || !ReferenceEquals(entry, ActiveEntry))
                return 0;
        }

        if (navigationApiState is not null)
        {
            entry.NavigationApiState = navigationApiState.Value;
        }

        // The active entry is populated again (its document state is reload pending)
        return Navigate(entry.Url, Document, NavigationHistoryBehavior.Replace, entry.DocumentState.SrcdocResource, postResource: entry.DocumentState.PostResource, traversalEntry: entry, reloadKeepsReferrer: keepReferrer);
    }

    /// <summary>https://html.spec.whatwg.org/multipage/browsing-the-web.html#navigate-to-a-fragment</summary>
    private void NavigateToFragment(UrlRecord url, NavigationHistoryBehavior historyHandling, UserNavigationInvolvement userInvolvement = UserNavigationInvolvement.None, Element? sourceElement = null, NavigationApiStateValue? navigationApiState = null, NavigationApiMethodTracker? apiMethodTracker = null, string? fragmentDirective = null, OriginRecord? initiatorOrigin = null)
    {
        var document = Document;
        var window = Window;

        // The navigate event of the fragment navigation, which can cancel or intercept it
        var destinationNavigationApiState = navigationApiState is null ? ActiveEntry.NavigationApiState : navigationApiState.Value;
        var navigationType = historyHandling == NavigationHistoryBehavior.Push ? NavigationType.Push : NavigationType.Replace;
        if (!window.Navigation.FirePushReplaceReloadNavigateEvent(navigationType, url, isSameDocument: true, userInvolvement, sourceElement, navigationApiState: destinationNavigationApiState, apiMethodTracker: apiMethodTracker))
            return;

        if (IsDestroyed || !ReferenceEquals(document, Document))
            return;

        // https://wicg.github.io/scroll-to-text-fragment/#extracting-the-fragment-directive: "when only the fragment has changed
        // and it did not specify a directive, the active entry's directive state is reused. This prevents a fragment change from
        // clobbering highlights"
        var entry = new SessionHistoryEntry(url, ActiveEntry.DocumentState)
        {
            ScrollRestoration = ActiveEntry.ScrollRestoration,
            NavigationApiState = destinationNavigationApiState,
            DirectiveState = fragmentDirective is null ? ActiveEntry.DirectiveState : new DirectiveState(fragmentDirective),
        };
        AddSessionHistoryEntry(entry, historyHandling, isSameDocument: true);
        document.SetUrl(url);
        UpdateDocumentForHistoryStepApplication(document, entry, navigationType);

        // The indicated part of the document is determined again
        document.IsTargetTextIndicated = false;
        var allowTextDirectiveScroll = document.CheckIfTextDirectiveCanBeScrolled(initiatorOrigin, userInvolvement, isSameDocumentNavigation: true);
        ScrollToTheFragment(document, allowTextDirectiveScroll);

        // "Set navigable's active document's pending text directives to null". As in Firefox, the text directives that are not
        // found in a document that is still being parsed stay pending: they are searched again when its parsing ends.
        if (document.PendingTextDirectives is not null && document.TargetTextRanges is null && document.ActiveParser is not null)
        {
            document.AllowTextDirectiveScroll = allowTextDirectiveScroll;
        }
        else
        {
            document.PendingTextDirectives = null;
        }
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/browsing-the-web.html#scroll-to-the-fragment-identifier: the target element
    /// is the indicated part (<see cref="Css.Selectors.HtmlElementStates.GetTargetElement"/>), its hidden ancestors are
    /// revealed, it is scrolled into view (block start, inline nearest; once the document is laid out, see
    /// <see cref="Css.Layout.LayoutEngine.ScrollIntoViewWhenLaidOut"/>), it is focused (or the viewport when it is not
    /// focusable), and it becomes the sequential focus navigation starting point. The <c>top</c> fragment scrolls to the
    /// beginning of the document.
    /// </summary>
    /// <param name="document">The document.</param>
    /// <param name="allowTextDirectiveScroll">Whether the document can scroll to the range of a text directive (https://wicg.github.io/scroll-to-text-fragment/#check-if-a-text-directive-can-be-scrolled).</param>
    /// <param name="scrollToBeginning">Whether the document scrolls to its beginning when its indicated part is null (the scroll behavior of the navigation API).</param>
    internal static void ScrollToTheFragment(Document document, bool allowTextDirectiveScroll = false, bool scrollToBeginning = false)
    {
        document.UpdateTargetFragment();

        // https://wicg.github.io/scroll-to-text-fragment/#invoking-text-directives: the first range of the pending text
        // directives is the indicated part of the document, and all the ranges are its target text (::target-text). Its target
        // element is the first common ancestor of its start and its end that is an element, whose hidden ancestors are
        // revealed, and the range is scrolled into view, centered in the block axis. As in the browsers, the target element is not focused (a link would be followed by the
        // Enter key): it only is the sequential focus navigation starting point. When the document is not allowed to scroll
        // to a text directive, the text is only highlighted, and the indicated part is the one of the fragment (the
        // specification returns: as in the browsers, the element of the fragment is still scrolled to).
        if (document.InvokePendingTextDirectives() is { } targetText && allowTextDirectiveScroll)
        {
            document.IsTargetTextIndicated = true;
            if (Css.Selectors.HtmlElementStates.GetTargetElement(document) is not { } targetTextElement)
                return;

            HtmlElement.RunAncestorRevealingAlgorithm(targetTextElement);
            if (!targetTextElement.IsConnected || !ReferenceEquals(targetTextElement.NodeDocument, document))
                return;

            if (Css.Cascade.ComputedStyleDeclarations.IsBeingRendered(targetTextElement))
            {
                document.GetLayoutEngine().ScrollIntoViewWhenLaidOut(targetTextElement, ScrollLogicalPosition.Center, ScrollLogicalPosition.Nearest, targetText);
            }

            if (targetText.StartContainer is { IsConnected: true } startContainer)
            {
                document.SequentialFocusNavigationStartingPoint = new(startContainer);
            }

            return;
        }

        // The indicated part is still the range of the text directives that were found before (the document scrolls to its
        // fragment again when its parsing ends)
        if (document.IsTargetTextIndicated && document.PendingTextDirectives is null)
            return;

        document.IsTargetTextIndicated = false;
        var indicatedElement = Css.Selectors.HtmlElementStates.GetTargetElement(document);
        document.ScrolledTargetElement = indicatedElement;
        if (indicatedElement is not { } target)
        {
            // https://html.spec.whatwg.org/multipage/browsing-the-web.html#the-indicated-part-of-the-document: "If fragment is the
            // empty string or an ASCII case-insensitive match for "top", then return the top of the document", which "scrolls to
            // the beginning of the document" (https://drafts.csswg.org/cssom-view/#scroll-to-the-beginning-of-the-document)
            if ((scrollToBeginning || (document.UrlRecord.Fragment is { } fragment && (fragment.Length == 0 || fragment.Equals("top", StringComparison.OrdinalIgnoreCase))))
                && document.LayoutEngineOrNull is { IsLayoutRequested: true } engine && engine.EnsureLayout() is not null)
            {
                _ = engine.PerformScroll(engine.ViewportScrollState, Css.Layout.PhysicalOffset.Zero, ScrollBehavior.Auto, document.DocumentElement);
            }

            return;
        }

        HtmlElement.RunAncestorRevealingAlgorithm(target);
        if (!target.IsConnected || !ReferenceEquals(target.NodeDocument, document))
            return;

        // "Scroll target into view, with behavior "auto", block "start", and inline "nearest"". The fragment of an SVG document
        // selects a view of the document (https://svgwg.org/svg2-draft/linking.html#SVGFragmentIdentifiers): as in the browsers,
        // it does not scroll the document, nor its parent documents (https://github.com/w3c/svgwg/issues/1219)
        if (document.DocumentElement is not SvgSvgElement && Css.Cascade.ComputedStyleDeclarations.IsBeingRendered(target))
        {
            document.GetLayoutEngine().ScrollIntoViewWhenLaidOut(target, ScrollLogicalPosition.Start, ScrollLogicalPosition.Nearest, snapsToTarget: true);
        }

        FocusModel.RunFocusingSteps(target, fallbackTarget: document);
        document.SequentialFocusNavigationStartingPoint = new(target);
    }

    /// <summary>https://html.spec.whatwg.org/multipage/browsing-the-web.html#update-document-for-history-step-application (for same-document navigations).</summary>
    private void UpdateDocumentForHistoryStepApplication(Document document, SessionHistoryEntry entry, NavigationType navigationType)
    {
        var oldUrl = document.LatestEntry?.Url ?? document.UrlRecord;
        if (ReferenceEquals(document.LatestEntry, entry))
            return;

        // https://wicg.github.io/scroll-to-text-fragment/#applying-directives-to-a-document: the text directives of an entry
        // whose directive state differs. A traversal does not scroll to the fragment: the text is only highlighted.
        if (!ReferenceEquals(document.LatestEntry?.DirectiveState, entry.DirectiveState))
        {
            document.PendingTextDirectives = TextDirectives.Parse(entry.DirectiveState.Value);
            if (navigationType == NavigationType.Traverse)
            {
                _ = document.InvokePendingTextDirectives();
                document.PendingTextDirectives = null;
                document.IsTargetTextIndicated = false;
            }
        }

        // https://wicg.github.io/soft-navigations/#sec-html-history: the URL change of the current interaction
        document.ProcessSameDocumentCommit(oldUrl, entry.Url, navigationType);

        document.LatestEntry = entry;
        var window = document.RelevantWindow!;
        window.History.RestoreState(entry);
        window.Navigation.UpdateEntriesForSameDocumentNavigation(entry, navigationType);
        window.FireEvent(new PopStateEvent("popstate", new PopStateEventInit { State = window.History.StateValue }));
        if (navigationType == NavigationType.Traverse)
        {
            RestorePersistedState(entry);
        }

        if (oldUrl.Fragment != entry.Url.Fragment)
        {
            var oldUrlString = oldUrl.Serialize();
            var newUrlString = entry.Url.Serialize();
            document.QueueGlobalTask(() => window.FireEvent(new HashChangeEvent("hashchange", new HashChangeEventInit { OldUrl = oldUrlString, NewUrl = newUrlString })));
        }

        Options.SameDocumentNavigated?.Invoke(CallbackContext.For(this));
    }

    /// <summary>https://html.spec.whatwg.org/multipage/browsing-the-web.html#url-and-history-update-steps</summary>
    internal void UpdateUrlAndHistory(UrlRecord newUrl, object? serializedData, bool hasSerializedData, NavigationHistoryBehavior historyHandling)
    {
        var document = Document;
        var activeEntry = ActiveEntry;
        var newEntry = new SessionHistoryEntry(newUrl, activeEntry.DocumentState)
        {
            ClassicHistoryApiState = hasSerializedData ? serializedData : activeEntry.ClassicHistoryApiState,
            ScrollRestoration = activeEntry.ScrollRestoration,
        };

        if (document.IsInitialAboutBlank || Top.IsPrerendering)
        {
            historyHandling = NavigationHistoryBehavior.Replace;
        }

        AddSessionHistoryEntry(newEntry, historyHandling, isSameDocument: true);
        if (hasSerializedData)
        {
            document.RelevantWindow!.History.RestoreState(newEntry);
        }

        var oldUrl = document.UrlRecord;
        document.SetUrl(newUrl, keepTargetElement: true);
        document.LatestEntry = newEntry;

        // https://wicg.github.io/soft-navigations/#sec-html-history: the URL change of the current interaction
        document.ProcessSameDocumentCommit(oldUrl, newUrl, historyHandling == NavigationHistoryBehavior.Push ? NavigationType.Push : NavigationType.Replace);
        document.RelevantWindow?.Navigation.UpdateEntriesForSameDocumentNavigation(newEntry, historyHandling == NavigationHistoryBehavior.Push ? NavigationType.Push : NavigationType.Replace);
        Options.SameDocumentNavigated?.Invoke(CallbackContext.For(this));
    }

    /// <summary>The parameters of the document being created by a navigation.</summary>
    private sealed class DocumentParameters
    {
        /// <summary>The response of the navigation, for a media document (see <see cref="Document.MediaDocumentResource"/>).</summary>
        public DocumentResource? MediaDocumentResource { get; set; }

        /// <summary>Whether the document shows a text resource (https://html.spec.whatwg.org/multipage/document-lifecycle.html#read-text).</summary>
        public bool IsTextDocument { get; set; }

        /// <summary>
        /// The URL of the document when it is not the URL of the response: the URL of a navigation that uses the response of a
        /// navigational prefetch that was not redirected, or the current URL of the request when a service worker responded
        /// with the response of another URL.
        /// </summary>
        public UrlRecord? PrefetchNavigationUrl { get; set; }

        public NavigationHistoryBehavior HistoryHandling { get; init; }

        /// <summary>The timing of the navigation (https://w3c.github.io/navigation-timing/), or null for a document that is loaded at once.</summary>
        public DocumentLoadTimingInfo? Timing { get; set; }

        /// <summary>The steps run with the size of the body at the end of the body of a response that arrives over time (the timing of the container of the navigable), or null.</summary>
        public Action<ulong>? ProcessResponseEndOfBody { get; set; }

        /// <summary>The preloads of the early hints of the navigation, committed by its document, or null.</summary>
        public EarlyHintPreloads? EarlyHints { get; set; }

        /// <summary>The size of the body of the response, or null when it arrives after the document is created.</summary>
        public ulong? BodySize { get; set; }

        public string Referrer { get; set; } = "";

        /// <summary>The referrer policy of the request of the document, which determines the referrer after a redirect.</summary>
        public string RequestReferrerPolicy { get; init; } = "";

        /// <summary>The referrer policy of the policy container of the document (the <c>Referrer-Policy</c> header, or the one of the initiator of an about:blank or srcdoc document).</summary>
        public string ReferrerPolicy { get; set; } = "";

        /// <summary>The <c>Last-Modified</c> header of the response (https://html.spec.whatwg.org/multipage/dom.html#dom-document-lastmodified).</summary>
        public DateTimeOffset? LastModified { get; set; }

        /// <summary>The language of the <c>Content-Language</c> header of the response (https://html.spec.whatwg.org/multipage/dom.html#language).</summary>
        public string? ContentLanguage { get; set; }

        /// <summary>The blob URL entry of the URL of a document loaded from a <c>blob:</c> URL (see <see cref="Document.UrlBlobEntry"/>).</summary>
        public FileApi.BlobUrlEntry? BlobUrlEntry { get; set; }

        /// <summary>The HTTP status code of the response (the status of the violations of the content security policies, https://w3c.github.io/webappsec-csp/#violation-status).</summary>
        public int Status { get; set; } = 200;

        /// <summary>The headers of the response, whose content security policies apply to the document (https://w3c.github.io/webappsec-csp/#parse-response-csp).</summary>
        public IReadOnlyList<KeyValuePair<string, string>> Headers { get; set; } = [];

        public string? Srcdoc { get; set; }

        /// <summary>The session history entry whose document a history traversal or a reload loads again, or null.</summary>
        public SessionHistoryEntry? TraversalEntry { get; set; }

        /// <summary>See <see cref="DocumentState.IsContainerNavigation"/>.</summary>
        public bool IsContainerNavigation { get; init; }

        /// <summary>Whether the request of the navigation is a <c>POST</c> request (a form submission).</summary>
        public bool IsPostNavigation { get; init; }

        /// <summary>The POST resource of the navigation, kept by the document state of its entry (reloaded and traversed with it).</summary>
        public PostResource? PostResource { get; init; }

        /// <summary>The content type of a document that the HTML parser creates for another type (a text document or a media document), or null.</summary>
        public string? ContentType { get; set; }

        /// <summary>The XML document whose XSLT transformation creates the document: the document replaces it in its window, or null.</summary>
        public Document? XsltSourceDocument { get; set; }

        /// <summary>The fragment directive removed from the URL of the navigation (or of its last redirect), or null (https://wicg.github.io/scroll-to-text-fragment/#fragment-directive).</summary>
        public string? FragmentDirective { get; set; }

        /// <summary>https://wicg.github.io/scroll-to-text-fragment/#navigation-params-user-involvement</summary>
        public UserNavigationInvolvement UserInvolvement { get; init; }

        /// <summary>The origin of the document that initiated the navigation, or null.</summary>
        public OriginRecord? InitiatorOrigin { get; init; }

        /// <summary>
        /// https://html.spec.whatwg.org/multipage/browsing-the-web.html#create-navigation-params-by-fetching: whether the
        /// response followed a redirect from a URL to a URL of another origin (the "was created via cross-origin redirects"
        /// of the document).
        /// </summary>
        public bool HasCrossOriginRedirects { get; set; }

        /// <summary>The origin of the top-level document of the document that started the navigation, or null (the partition of the visited links).</summary>
        public OriginRecord? InitiatorTopLevelOrigin { get; init; }

        /// <summary>https://wicg.github.io/scroll-to-text-fragment/#request-text-directive-user-activation (of the request of the navigation)</summary>
        public bool TextDirectiveUserActivation { get; init; }

        /// <summary>https://html.spec.whatwg.org/multipage/browsing-the-web.html#navigation-params-iframe-referrer-policy: the referrer policy of the iframe container when the navigation started, or null to get it now.</summary>
        public string? IframeElementReferrerPolicy { get; init; }

        /// <summary>The sandboxing flags of the navigable when the navigation started (the target snapshot params), or null to get them when the document is created.</summary>
        public SandboxingFlags? TargetSandboxingFlags { get; init; }

        /// <summary>Whether the source document allows downloading (the source snapshot params): it is not sandboxed without allow-downloads.</summary>
        public bool SourceAllowsDownloading { get; init; } = true;

        public Document? OriginDocument { get; set; }

        public bool OpaqueOrigin { get; set; }

        /// <summary>Whether the document is the error document of a navigation whose response is a network error.</summary>
        public bool IsNetworkError { get; set; }

        public UrlRecord? AboutBaseUrl { get; set; }

        /// <summary>The opener policy of the response of a top-level navigation, or null for the default policy.</summary>
        public OpenerPolicy? OpenerPolicy { get; set; }

        /// <summary>The document whose opener policy <see cref="OpenerPolicy"/> is inherited from, or null (see <see cref="Document.OpenerPolicyReportingDocument"/>).</summary>
        public Document? OpenerPolicyReportingDocument { get; set; }

        /// <summary>The document that initiated the navigation, or null (the navigation source of the opener policy enforcement).</summary>
        public Document? SourceDocument { get; init; }

        /// <summary>Whether the navigation is initiated by the active document of the navigable, and its environment has storage access (https://privacycg.github.io/storage-access/#navigation).</summary>
        public bool SourceHasStorageAccess { get; init; }

        /// <summary>The origin of the document that had storage access when the navigation started.</summary>
        public OriginRecord? StorageAccessOrigin { get; init; }

        /// <summary>Whether the environment of the new document has storage access (https://privacycg.github.io/storage-access-headers/#navigation-integration).</summary>
        public bool HasStorageAccess { get; set; }

        /// <summary>The result of the enforcement of the opener policy of the response, which tells whether the navigation switches browsing context group.</summary>
        public OpenerPolicyEnforcementResult? OpenerPolicyEnforcementResult { get; set; }

        /// <summary>The reserved client of the fetch of the navigation (its id and its active service worker), or null.</summary>
        public ReservedClient? ReservedClient { get; set; }

        /// <summary>The embedder policy inherited by a document of a local scheme (the one of its initiator or its parent), or null to obtain it from the headers.</summary>
        public EmbedderPolicy? EmbedderPolicy { get; set; }

        /// <summary>The document isolation policy inherited with <see cref="EmbedderPolicy"/>.</summary>
        public EmbedderPolicyValue DocumentIsolationPolicy { get; set; }

        /// <summary>
        /// The policy container of a document that does not get the policies of its response
        /// (https://html.spec.whatwg.org/multipage/browsers.html#determining-navigation-params-policy-container): the one of
        /// the initiator of a document of a local scheme, of the parent of a srcdoc document, of the session history entry, or
        /// of the document replaced by the result of a <c>javascript:</c> URL. Null for the policies of the response headers.
        /// </summary>
        public PolicyContainer? PolicyContainer { get; set; }

        /// <summary>The address space of the response (see <see cref="DocumentResource.AddressSpace"/>), or null.</summary>
        public IPAddressSpace? AddressSpace { get; set; }

        /// <summary>
        /// The required CSP of the navigation params (https://w3c.github.io/webappsec-cspee/#navigation-params-required-csp):
        /// the serialized policy that the document must enforce, or null.
        /// </summary>
        public string? RequiredContentSecurityPolicy { get; set; }

        /// <summary>
        /// The required connection allowlist of the navigation params (https://w3c.github.io/connection-allowlists/#navigation-params-required-connection-allowlist):
        /// the serialized allowlist that the document must enforce, or null.
        /// </summary>
        public string? RequiredConnectionAllowlist { get; set; }

        /// <summary>The required document policy of the navigable (https://wicg.github.io/document-policy/#required-document-policy), for the <c>Sec-Required-Document-Policy</c> header.</summary>
        public DocumentPolicyRecord RequiredDocumentPolicy { get; set; } = DocumentPolicyRecord.Empty;
    }
}
