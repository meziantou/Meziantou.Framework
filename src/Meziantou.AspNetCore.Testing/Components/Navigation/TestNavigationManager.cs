using System.Runtime.ExceptionServices;
using Meziantou.AspNetCore.Testing.Components.Internals;
using Meziantou.Framework.WebPlatform.Dom;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using NavigationOptions = Microsoft.AspNetCore.Components.NavigationOptions;

namespace Meziantou.AspNetCore.Testing.Components.Navigation;

/// <summary>
/// The <see cref="NavigationManager"/> of a <see cref="ComponentTestHost"/>. The navigations within the base URI update the
/// URL of the document (<c>history.pushState()</c>) and notify the router, and so do the traversals of the history of the page
/// (<c>history.back()</c>); the other navigations are recorded in <see cref="History"/> without leaving the page.
/// </summary>
public sealed class TestNavigationManager : NavigationManager
{
    private readonly PendingWork _pendingWork;
    private readonly EventLoopDispatcher _dispatcher;
    private readonly List<NavigationHistoryEntry> _history = [];

    // The states of the entries of the session history of the page, by key of the entry
    private readonly Dictionary<string, string?> _historyEntryStates = new(StringComparer.Ordinal);
    private Window? _window;
    private long _currentHistoryIndex;
    private bool _hasLocationChangingHandlers;
    private TaskCompletionSource? _ignoredTraversal;

    internal TestNavigationManager(PendingWork pendingWork, EventLoopDispatcher dispatcher)
    {
        _pendingWork = pendingWork;
        _dispatcher = dispatcher;
    }

    /// <summary>Gets the navigations, in the order they were requested. The traversals of the history of the page are not navigations.</summary>
    public IReadOnlyList<NavigationHistoryEntry> History => _history;

    internal void Initialize(string baseUri, string uri, Window window)
    {
        Initialize(baseUri, uri);
        _window = window;
        _currentHistoryIndex = window.Navigation.CurrentEntry?.Index ?? 0;
        window.AddEventListener("popstate", OnPopState);
    }

    /// <summary>Returns whether an absolute URI is in the application: the base URI, with or without its trailing slash, or a URI below it.</summary>
    internal bool IsWithinBaseUri(string absoluteUri)
    {
        var baseUri = BaseUri.AsSpan().TrimEnd('/');
        return absoluteUri.AsSpan().StartsWith(baseUri, StringComparison.Ordinal)
            && (absoluteUri.Length == baseUri.Length || absoluteUri[baseUri.Length] is '/' or '?' or '#');
    }

    internal void NavigateFromLink(string uri) => Navigate(uri, new NavigationOptions(), isInterceptedLink: true);

    /// <inheritdoc />
    protected override void NavigateToCore(string uri, NavigationOptions options) => Navigate(uri, options, isInterceptedLink: false);

    private void Navigate(string uri, NavigationOptions options, bool isInterceptedLink)
        => _pendingWork.TrackAndObserve(PerformNavigationAsync(uri, options, isInterceptedLink), $"the navigation to '{uri}'");

    private async Task PerformNavigationAsync(string uri, NavigationOptions options, bool isInterceptedLink)
    {
        var absoluteUri = ToAbsoluteUri(uri).AbsoluteUri;
        var shouldContinue = await NotifyLocationChangingAsync(absoluteUri, options.HistoryEntryState, isInterceptedLink).ConfigureAwait(true);
        if (!shouldContinue)
            return;

        _history.Add(new NavigationHistoryEntry(absoluteUri, options, isInterceptedLink));

        // The page of another application is not opened: the components stay on their page
        if (!IsWithinBaseUri(absoluteUri))
            return;

        if (!options.ForceLoad && _window is not null)
        {
            if (options.ReplaceHistoryEntry)
            {
                _window.History.ReplaceState(data: null, "", absoluteUri);
            }
            else
            {
                _window.History.PushState(data: null, "", absoluteUri);
            }

            if (_window.Navigation.CurrentEntry is { } entry)
            {
                _currentHistoryIndex = entry.Index;
                _historyEntryStates[entry.Key] = options.HistoryEntryState;
            }
        }

        ChangeLocation(absoluteUri, options.HistoryEntryState, isInterceptedLink);
    }

    private void ChangeLocation(string absoluteUri, string? state, bool isInterceptedLink)
    {
        Uri = absoluteUri;
        HistoryEntryState = state;
        NotifyLocationChanged(isInterceptedLink);
    }

    private void OnPopState(Event domEvent)
    {
        if (_ignoredTraversal is { } ignoredTraversal)
        {
            _ignoredTraversal = null;
            ignoredTraversal.SetResult();
            return;
        }

        using (_dispatcher.Enter())
        {
            _pendingWork.TrackAndObserve(PerformTraversalAsync(), "the traversal of the history of the page");
        }
    }

    // https://github.com/dotnet/aspnetcore/blob/main/src/Components/Web.JS/src/Services/NavigationManager.ts (onBrowserInitiatedPopState)
    private async Task PerformTraversalAsync()
    {
        var window = _window!;
        var absoluteUri = window.Location.Href;
        var entry = window.Navigation.CurrentEntry;
        var state = entry is null ? null : _historyEntryStates.GetValueOrDefault(entry.Key);
        var delta = entry is null ? 0 : (int)(entry.Index - _currentHistoryIndex);
        if (!IsWithinBaseUri(absoluteUri))
            return;

        if (_hasLocationChangingHandlers && delta != 0)
        {
            // Come back to the current entry until the handlers accept the navigation
            await TraverseWithoutNotificationAsync(window, -delta).ConfigureAwait(true);
            if (!await NotifyLocationChangingAsync(absoluteUri, state, isNavigationIntercepted: false).ConfigureAwait(true))
                return;

            await TraverseWithoutNotificationAsync(window, delta).ConfigureAwait(true);
        }

        _currentHistoryIndex = window.Navigation.CurrentEntry?.Index ?? _currentHistoryIndex;
        ChangeLocation(absoluteUri, state, isInterceptedLink: true);
    }

    private Task TraverseWithoutNotificationAsync(Window window, int delta)
    {
        // The continuation is posted to the event loop: it runs after the event
        _ignoredTraversal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.History.Go(delta);
        return _ignoredTraversal.Task;
    }

    /// <inheritdoc />
    protected override void SetNavigationLockState(bool value) => _hasLocationChangingHandlers = value;

    /// <inheritdoc />
    protected override void HandleLocationChangingHandlerException(Exception ex, LocationChangingContext context) => ExceptionDispatchInfo.Throw(ex);
}
