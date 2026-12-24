using System.Text.Json.Nodes;
using Meziantou.Framework.WebPlatform.DevTools.Runtime;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.DevTools.Targets;

/// <summary>
/// A frame of a page: a browsing context (the main frame is the top-level browsing context of the page, its identifier is the
/// identifier of the target). Its state is used on the thread of the browser context.
/// </summary>
internal sealed class FrameState(PageTarget target, string frameId, FrameState? parentFrame)
{
    private readonly List<NavigationWaiter> _navigationWaiters = [];

    /// <summary>The last navigation started by the client (<c>Page.navigate</c>, <c>Page.reload</c>), and the referrer that it gave.</summary>
    private (int Id, string? Referrer) _clientNavigation;

    public PageTarget Target { get; } = target;

    public string FrameId { get; } = frameId;

    public FrameState? ParentFrame { get; } = parentFrame;

    /// <summary>Gets or sets the browsing context of the frame (null until the page runs).</summary>
    public BrowsingContext? BrowsingContext { get; set; }

    /// <summary>Gets or sets the current document (null until the page runs).</summary>
    public Document? Document { get; set; }

    public string Url { get; set; } = "about:blank";

    /// <summary>
    /// Gets or sets whether the document is the initial empty document of a popup: as Chromium, its URL is reported as an
    /// empty string, and the clients wait for the first navigation of the popup.
    /// </summary>
    public bool IsInitialEmptyDocument { get; set; }

    public string Name { get; set; } = "";

    public string MimeType { get; set; } = "text/html";

    /// <summary>Gets or sets the identifier of the current document (the <c>loaderId</c> of the protocol).</summary>
    public string LoaderId { get; set; } = Protocol.CdpConnection.CreateId();

    /// <summary>Gets or sets the identifier of the document of the ongoing navigation: the identifier of its request.</summary>
    public string? PendingLoaderId { get; set; }

    /// <summary>Gets or sets the error of the request of the ongoing navigation (e.g. <c>net::ERR_FAILED</c>).</summary>
    public string? PendingNavigationError { get; set; }

    /// <summary>Gets or sets whether the frame loads a document: <c>Page.frameStartedLoading</c> was sent, and not <c>Page.frameStoppedLoading</c>.</summary>
    public bool IsLoading { get; set; }

    /// <summary>
    /// Gets or sets whether <see cref="IsLoading"/> is the one of a navigation whose document is not committed yet: the frame stops
    /// loading when the navigation ends without document. Once the document is committed, the frame loads until its load event.
    /// </summary>
    public bool IsLoadingNavigation { get; set; }

    /// <summary>Gets or sets the number of navigations of the frame that did not change its document.</summary>
    public int SameDocumentNavigationCount { get; set; }

    public ScriptContext? MainWorld { get; set; }

    public Dictionary<string, ScriptContext> IsolatedWorlds { get; } = new(StringComparer.Ordinal);

    /// <summary>Gets the lifecycle events of the current document (sent again when a client enables them).</summary>
    public List<(string Name, double Timestamp)> LifecycleEvents { get; } = [];

    public bool IsDetached { get; private set; }

    public int InflightRequests { get; set; }

    public int NetworkIdleGeneration { get; set; }

    public string SecurityOrigin
    {
        get
        {
            if (Uri.TryCreate(Url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "ws" or "wss")
                return uri.GetLeftPart(UriPartial.Authority);

            return Url.StartsWith("about:", StringComparison.Ordinal) && ParentFrame is not null ? ParentFrame.SecurityOrigin : "://";
        }
    }

    public IEnumerable<ScriptContext> GetExecutionContexts()
    {
        if (MainWorld is not null)
            yield return MainWorld;

        foreach (var world in IsolatedWorlds.Values)
        {
            yield return world;
        }
    }

    /// <summary>The <c>Frame</c> of the protocol.</summary>
    public JsonObject ToPayload()
    {
        var url = IsInitialEmptyDocument ? "" : Url;
        string? fragment = null;
        var hash = url.IndexOf('#', StringComparison.Ordinal);
        if (hash >= 0)
        {
            fragment = url[hash..];
            url = url[..hash];
        }

        var payload = new JsonObject { ["id"] = FrameId };
        if (ParentFrame is not null)
        {
            payload["parentId"] = ParentFrame.FrameId;
        }

        payload["loaderId"] = LoaderId;
        payload["name"] = Name;
        payload["url"] = url;
        if (fragment is not null)
        {
            payload["urlFragment"] = fragment;
        }

        payload["domainAndRegistry"] = "";
        payload["securityOrigin"] = SecurityOrigin;
        payload["mimeType"] = MimeType;
        payload["secureContextType"] = Url.StartsWith("https:", StringComparison.OrdinalIgnoreCase) || Url.StartsWith("http://localhost", StringComparison.OrdinalIgnoreCase) || Url.StartsWith("http://127.0.0.1", StringComparison.OrdinalIgnoreCase) ? "Secure" : "InsecureScheme";
        payload["crossOriginIsolatedContextType"] = "NotIsolated";
        payload["gatedAPIFeatures"] = new JsonArray();
        return payload;
    }

    /// <summary>
    /// Sets the navigation that the client started: its request is not reported as a navigation of the page
    /// (<c>Page.frameRequestedNavigation</c>).
    /// </summary>
    /// <param name="navigationId">The identifier that <see cref="Dom.BrowsingContext.NavigateFromBrowserUI"/> returned: 0 when no navigation started.</param>
    /// <param name="referrer">The referrer of the request, or null for the one of the page.</param>
    public void SetClientNavigation(int navigationId, string? referrer = null)
    {
        // A navigation to a fragment does not replace the ongoing navigation
        if (navigationId != 0)
        {
            _clientNavigation = (navigationId, referrer);
        }
    }

    /// <summary>Returns whether the client started a navigation, and the referrer that it gave.</summary>
    public bool IsClientNavigation(int navigationId, out string? referrer)
    {
        referrer = _clientNavigation.Id == navigationId ? _clientNavigation.Referrer : null;
        return _clientNavigation.Id == navigationId;
    }

    /// <summary>Adds a navigation started by the client (<c>Page.navigate</c>), that ends with a result.</summary>
    public NavigationWaiter AddNavigationWaiter(int navigationId)
    {
        var waiter = new NavigationWaiter(navigationId);
        _navigationWaiters.Add(waiter);
        return waiter;
    }

    public void RemoveNavigationWaiter(NavigationWaiter waiter) => _navigationWaiters.Remove(waiter);

    /// <summary>The request of a navigation starts: the navigations that the client started before are aborted.</summary>
    public void OnNavigationRequested(int navigationId, string loaderId)
    {
        var waiter = _navigationWaiters.Find(waiter => waiter.NavigationId == navigationId);
        waiter?.LoaderId = loaderId;
        AbortNavigations(waiter);
        PendingLoaderId = loaderId;
        PendingNavigationError = null;
    }

    /// <summary>The request of a navigation was canceled: the navigation ended without document.</summary>
    public void OnNavigationAborted(string loaderId)
    {
        if (PendingLoaderId == loaderId)
        {
            PendingLoaderId = null;
        }

        if (_navigationWaiters.Find(waiter => waiter.LoaderId == loaderId) is { } waiter)
        {
            Abort(waiter);
        }
    }

    /// <summary>The frame does not navigate anymore, and its document was not replaced: all the navigations of the client are aborted.</summary>
    public void OnNavigationEndedWithoutDocument()
    {
        PendingLoaderId = null;
        AbortNavigations(next: null);
    }

    /// <summary>A document was committed: it ends the navigation of its request, or the last navigation when it has no request (e.g. <c>about:blank</c>), and aborts the previous ones.</summary>
    public void CompleteNavigation(string loaderId, string? errorText)
    {
        var waiter = _navigationWaiters.Find(waiter => waiter.LoaderId == loaderId) ?? (_navigationWaiters is [.., { LoaderId: null } last] ? last : null);
        AbortNavigations(waiter);
        if (waiter is not null)
        {
            _navigationWaiters.Remove(waiter);
            waiter.Completion.TrySetResult(new NavigationResult(loaderId, errorText));
        }
    }

    /// <summary>Aborts the navigations of the client that were started before a navigation, or all of them.</summary>
    private void AbortNavigations(NavigationWaiter? next)
    {
        while (_navigationWaiters is [var first, ..] && !ReferenceEquals(first, next))
        {
            Abort(first);
        }
    }

    /// <summary>Aborts a navigation of the client that has not ended.</summary>
    public void Abort(NavigationWaiter waiter)
    {
        _navigationWaiters.Remove(waiter);
        waiter.Completion.TrySetResult(new NavigationResult(waiter.LoaderId ?? Protocol.CdpConnection.CreateId(), "net::ERR_ABORTED"));
    }

    public void OnDetached()
    {
        IsDetached = true;
        foreach (var context in GetExecutionContexts())
        {
            context.Destroy();
        }

        AbortNavigations(next: null);
    }
}

/// <summary>A navigation started by the client (<c>Page.navigate</c>) that has not ended.</summary>
/// <param name="navigationId">The identifier of the navigation (<see cref="BrowsingContext.OngoingNavigationId"/> until it ends).</param>
internal sealed class NavigationWaiter(int navigationId)
{
    public int NavigationId { get; } = navigationId;

    /// <summary>Gets or sets the identifier of the request of the navigation, or null when it has none yet.</summary>
    public string? LoaderId { get; set; }

    public TaskCompletionSource<NavigationResult> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}

/// <summary>The end of a navigation started by the client: the identifier of the new document, or an error.</summary>
internal sealed record NavigationResult(string LoaderId, string? ErrorText);
