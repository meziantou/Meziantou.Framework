using Meziantou.Framework.WebPlatform.Urls;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>The result of the application of a history step (https://html.spec.whatwg.org/multipage/browsing-the-web.html#apply-the-history-step).</summary>
internal enum HistoryStepResult
{
    Applied,
    CanceledByNavigate,
    InitiatorDisallowed,
}

/// <summary>A session history entry (https://html.spec.whatwg.org/multipage/browsing-the-web.html#session-history-entry).</summary>
internal sealed class SessionHistoryEntry(UrlRecord url, DocumentState documentState)
{
    /// <summary>
    /// https://html.spec.whatwg.org/multipage/browsing-the-web.html#she-step: the step of the joint session history of the
    /// traversable, or -1 ("pending") until the entry is added to the session history.
    /// </summary>
    public int Step { get; set; } = -1;

    public UrlRecord Url { get; } = url;

    /// <summary>https://html.spec.whatwg.org/multipage/browsing-the-web.html#she-document-state</summary>
    public DocumentState DocumentState { get; } = documentState;

    /// <summary>The document of the document state, or null when it was destroyed (it was not kept in the back/forward cache).</summary>
    public Document? Document => DocumentState.Document;

    /// <summary>https://html.spec.whatwg.org/multipage/browsing-the-web.html#she-classic-history-api-state: the serialized state, or null for the serialization of null.</summary>
    public object? ClassicHistoryApiState { get; init; }

    /// <summary>https://html.spec.whatwg.org/multipage/browsing-the-web.html#she-navigation-api-state: the serialized state, or null for the serialization of undefined.</summary>
    public object? NavigationApiState { get; set; }

    /// <summary>https://html.spec.whatwg.org/multipage/browsing-the-web.html#she-navigation-api-key</summary>
    public string NavigationApiKey { get; set; } = Guid.NewGuid().ToString("D");

    /// <summary>https://html.spec.whatwg.org/multipage/browsing-the-web.html#she-navigation-api-id</summary>
    public string NavigationApiId { get; set; } = Guid.NewGuid().ToString("D");

    public ScrollRestoration ScrollRestoration { get; set; }

    /// <summary>https://wicg.github.io/scroll-to-text-fragment/#she-directive-state</summary>
    public DirectiveState DirectiveState { get; set; } = new(null);

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/browsing-the-web.html#she-scroll-position: the scroll position of the viewport saved
    /// when the entry stopped being the active entry (the scroll positions of the other scrollable regions are not saved), or null.
    /// </summary>
    internal Css.Layout.PhysicalOffset? ScrollPositionData { get; set; }

    /// <summary>
    /// The form control state of the persisted user state (https://html.spec.whatwg.org/multipage/browsing-the-web.html#she-other):
    /// the state of the form controls of the document saved when the document was destroyed, which a traversal that loads the
    /// document again restores, or null.
    /// </summary>
    internal FormControlState? PersistedFormControlState { get; set; }
}

/// <summary>
/// The directive state of session history entries (https://wicg.github.io/scroll-to-text-fragment/#directive-state): the
/// fragment directive of the URL of the navigation that created the entry, which is removed from the URL of the entry.
/// The entries of the fragment navigations that specify no directive share the one of the previous entry.
/// </summary>
internal sealed class DirectiveState(string? value)
{
    /// <summary>The fragment directive, or null.</summary>
    public string? Value { get; set; } = value;
}

/// <summary>
/// The document state of session history entries (https://html.spec.whatwg.org/multipage/browsing-the-web.html#document-state-2):
/// the entries of a document share it, and it holds the session histories of the child navigables of the document.
/// </summary>
internal sealed class DocumentState(Document? document)
{
    /// <summary>The document, or null when it was destroyed: a traversal to an entry of the document state loads it again.</summary>
    public Document? Document { get; set; } = document;

    /// <summary>https://html.spec.whatwg.org/multipage/browsing-the-web.html#document-state-origin: the origin of the document when it was created.</summary>
    public OriginRecord? Origin { get; set; } = document?.Origin;

    /// <summary>The referrer policy of the document when it was destroyed (its <c>Referrer-Policy</c> header or meta element).</summary>
    public string DocumentReferrerPolicy { get; set; } = "";

    /// <summary>https://html.spec.whatwg.org/multipage/browsing-the-web.html#document-state-request-referrer-policy</summary>
    public string RequestReferrerPolicy { get; set; } = ReferrerPolicies.Default;

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/browsing-the-web.html#document-state-about-base-url: the fallback base URL of
    /// an about:blank or about:srcdoc document when it was created, which a traversal gives to the document it loads again.
    /// </summary>
    public UrlRecord? AboutBaseUrl { get; set; } = document?.AboutBaseUrl;

    /// <summary>Whether the document of the document state is an initial about:blank document.</summary>
    public bool IsInitialAboutBlank { get; init; } = document?.IsInitialAboutBlank ?? false;

    /// <summary>
    /// Whether the container of the navigable navigated it to the document (e.g. the <c>src</c> attribute of an iframe), and
    /// not the document itself or another one. It is the only document whose opaque origin is the declared origin of the
    /// container (see <see cref="PermissionsPolicyAllowlist.SrcOrigin"/>), also when a traversal or a reload loads it again.
    /// </summary>
    public bool IsContainerNavigation { get; set; } = document?.IsInitialAboutBlank ?? false;

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/browsing-the-web.html#document-state-history-policy-container: the policy
    /// container of a document whose URL requires storing the policy container in history (a local URL that is not a
    /// <c>blob:</c> URL), which a traversal or a reload gives to the document it loads again, or null.
    /// </summary>
    public PolicyContainer? HistoryPolicyContainer { get; set; }

    /// <summary>
    /// Whether <see cref="InitiatorOriginDocument"/> is set: the initiator origin of the document state of an about: document
    /// (https://html.spec.whatwg.org/multipage/browsing-the-web.html#document-state-initiator-origin), which a traversal gives
    /// to the document again, whatever the active document is.
    /// </summary>
    public bool HasInitiatorOrigin { get; set; }

    /// <summary>The document that holds the initiator origin, or null for an opaque origin.</summary>
    public Document? InitiatorOriginDocument { get; set; }

    /// <summary>
    /// The opener policy of the document when it was created. A traversal gives it to an about:blank or a same-origin
    /// <c>blob:</c> document again: these documents inherit the policy of their initiator, which is not the active document.
    /// </summary>
    public OpenerPolicy? OpenerPolicy { get; } = document?.OpenerPolicy;

    /// <summary>The document whose opener policy <see cref="OpenerPolicy"/> is (see <see cref="Document.OpenerPolicyReportingDocument"/>), or null.</summary>
    public Document? OpenerPolicyReportingDocument { get; } = document?.OpenerPolicyReportingDocument;

    /// <summary>
    /// The initiator origin of the navigation that created the document state
    /// (https://html.spec.whatwg.org/multipage/browsing-the-web.html#document-state-initiator-origin), or null when no
    /// document initiated it: a traversal that fetches the document again uses it as the origin of the request (its
    /// <c>Sec-Fetch-Site</c> header), not the origin of the document that initiates the traversal.
    /// </summary>
    public OriginRecord? RequestInitiatorOrigin { get; set; }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/browsing-the-web.html#document-state-request-referrer: the referrer of the
    /// navigation that created the document state (the empty string for none), the referrer of the request (and the
    /// <c>document.referrer</c>) of a traversal that fetches the document again.
    /// </summary>
    public string RequestReferrer { get; set; } = "";

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/browsing-the-web.html#document-state-created-via-cross-origin-redirects: set
    /// when a document created via cross-origin redirects is stored in the document state, and never reset (it also applies
    /// when a traversal or a reload loads the document again).
    /// </summary>
    public bool WasCreatedViaCrossOriginRedirects { get; set; }

    /// <summary>
    /// The required CSP (https://w3c.github.io/webappsec-cspee/#navigation-params-required-csp) enforced by a <c>blob:</c>
    /// document, whose policy container is not stored in the session history: a traversal enforces it again.
    /// </summary>
    public string? HistoryRequiredContentSecurityPolicy { get; set; }

    /// <summary>The srcdoc resource of the document state, used to load an iframe srcdoc document again.</summary>
    public string? SrcdocResource { get; init; }

    /// <summary>
    /// The POST resource of the document state (https://html.spec.whatwg.org/multipage/browsing-the-web.html#document-state-resource):
    /// the body of the form submission that created the document, sent again when the entry is reloaded or traversed to.
    /// </summary>
    public PostResource? PostResource { get; init; }

    /// <summary>https://html.spec.whatwg.org/multipage/browsing-the-web.html#document-state-nested-histories</summary>
    public List<NestedHistory> NestedHistories { get; } = [];

    /// <summary>
    /// The nested histories of the child navigables of the previous document of the document state, when a traversal or a
    /// reload loads the document again: the child navigables created while the new document is loading take them over in
    /// order (see <see cref="BrowsingContext.TryTakeOverNestedHistory"/>), or null.
    /// </summary>
    public List<NestedHistory>? NestedHistoriesToTakeOver { get; set; }

    /// <summary>Whether the child navigables that take over a nested history restore its entry (a traversal), instead of loading the URL of their container (a reload).</summary>
    public bool RestoresNestedHistories { get; set; }
}

/// <summary>The session history of a child navigable (https://html.spec.whatwg.org/multipage/browsing-the-web.html#nested-history).</summary>
internal sealed class NestedHistory(BrowsingContext navigable)
{
    /// <summary>The child navigable (its id): a child navigable created when the document is loaded again takes it over.</summary>
    public BrowsingContext Navigable { get; set; } = navigable;

    public List<SessionHistoryEntry> Entries { get; } = [];
}

// The joint session history (https://html.spec.whatwg.org/multipage/browsing-the-web.html#session-history-infrastructure):
// the top-level traversable holds its session history entries, whose document states hold the session histories of the
// child navigables, and the current session history step. The modifications are applied synchronously by the tasks of the
// event loop (the session history traversal queue is not a separate queue).
public sealed partial class BrowsingContext
{
    /// <summary>The session history entries of the traversable (https://html.spec.whatwg.org/multipage/document-sequences.html#tn-session-history-entries).</summary>
    private readonly List<SessionHistoryEntry> _sessionHistory = [];

    /// <summary>https://html.spec.whatwg.org/multipage/document-sequences.html#tn-current-session-history-step (of the traversable).</summary>
    internal int CurrentStep { get; private set; }

    /// <summary>https://html.spec.whatwg.org/multipage/document-sequences.html#nav-active-history-entry</summary>
#pragma warning disable IDE0370 // False positive: the constructor does not set the entries (CS8618)
    internal SessionHistoryEntry ActiveEntry { get; private set; } = null!;

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/document-sequences.html#nav-current-history-entry: the entry of the current
    /// step, which a traversal changes before the entry becomes the active entry (by a task).
    /// </summary>
    internal SessionHistoryEntry CurrentEntry { get; private set; } = null!;
#pragma warning restore IDE0370

    /// <summary>
    /// Whether the ongoing navigation is a traversal (https://html.spec.whatwg.org/multipage/browsing-the-web.html#ongoing-navigation):
    /// a cross-document traversal is loading the document of an entry, and the other navigations are ignored until it completes.
    /// </summary>
    private bool _isTraversalOngoing;

    /// <summary>Whether the document of the ongoing traversal is replacing the active document, whose last events are fired (e.g. pagehide).</summary>
    private bool _isTraversalCommitting;

    /// <summary>
    /// The last traversal (of the traversable) that changes a single navigable, with the steps before and after it: the step
    /// before it is restored when the traversal is abandoned (see <see cref="AbandonOngoingTraversal"/>).
    /// </summary>
    private (BrowsingContext Navigable, int PreviousStep, int Step)? _lastTraversal;

    /// <summary>The maximum number of navigations and history updates of a navigable in <see cref="NavigationRateLimitInterval"/> (as in Chromium and Firefox).</summary>
    private const int NavigationRateLimit = 200;

    /// <summary>The maximum number of steps of the session history of a traversable (as in Chromium and Firefox).</summary>
    internal const int MaxSessionHistorySteps = 50;

    private static readonly TimeSpan NavigationRateLimitInterval = TimeSpan.FromSeconds(10);

    private int _navigationRateLimitCount;
    private long _navigationRateLimitStart;

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/document-sequences.html#allowed-to-perform-a-navigation-or-history-update: as in
    /// the browsers, a navigable is blocked after 200 navigations or history updates (the Location navigations,
    /// <c>pushState()</c>, <c>replaceState()</c> and the traversals of <c>history.go()</c>) in 10 seconds, so that a script
    /// cannot flood the session history or reload a document endlessly.
    /// </summary>
    internal bool IsAllowedToPerformNavigationOrHistoryUpdate()
    {
        var timeProvider = EventLoop.TimeProvider;
        var now = timeProvider.GetTimestamp();
        if (_navigationRateLimitCount == 0 || timeProvider.GetElapsedTime(_navigationRateLimitStart, now) >= NavigationRateLimitInterval)
        {
            _navigationRateLimitStart = now;
            _navigationRateLimitCount = 0;
        }

        _navigationRateLimitCount++;
        return _navigationRateLimitCount <= NavigationRateLimit;
    }

    /// <summary>Sets the active entry, which is also the current entry.</summary>
    private void SetActiveEntry(SessionHistoryEntry entry)
    {
        SavePersistedState(ActiveEntry);
        ActiveEntry = entry;
        CurrentEntry = entry;
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/browsing-the-web.html#save-persisted-state: saves the scroll position of the viewport
    /// of the document in its entry (only when the document was laid out: the scroll positions of a document that was never
    /// laid out are 0).
    /// </summary>
    private void SavePersistedState(SessionHistoryEntry? entry)
    {
        if (entry is not null && ReferenceEquals(entry.Document, Document))
        {
            entry.ScrollPositionData = Document.LayoutEngineOrNull is { IsLayoutRequested: true } engine ? engine.ViewportScrollState.Offset : Css.Layout.PhysicalOffset.Zero;
        }
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/browsing-the-web.html#restore-persisted-user-state: "If entry's scroll restoration mode
    /// is "auto", and entry's document's relevant global object's navigation API's suppress normal scroll restoration during
    /// ongoing navigation is false, then restore scroll position data given entry" (a scroll of the viewport with the root
    /// element as the associated element: smooth with <c>scroll-behavior: smooth</c>, as in the browsers).
    /// </summary>
    private void RestorePersistedState(SessionHistoryEntry entry)
    {
        if (entry.ScrollRestoration == ScrollRestoration.Auto && Document.RelevantWindow?.Navigation.SuppressNormalScrollRestorationDuringOngoingNavigation is not true)
        {
            RestoreScrollPositionData(entry);
        }
    }

    /// <summary>
    /// The scroll position of a document that a reload or a traversal loads again, once it is parsed: as in the browsers, the
    /// document does not scroll to its fragment (its <c>:target</c> and its text directives are still updated). In the "auto"
    /// scroll restoration mode, it is scrolled to the position saved in its entry; in the "manual" mode, it stays at the top.
    /// </summary>
    internal void RestoreLoadedDocumentScrollPosition(Document document, SessionHistoryEntry entry)
    {
        document.UpdateTargetFragment();
        _ = document.InvokePendingTextDirectives();
        document.IsTargetTextIndicated = false;
        if (entry.ScrollPositionData is { } position && position != Css.Layout.PhysicalOffset.Zero)
        {
            _ = document.GetLayoutEngine();
            RestorePersistedState(entry);
        }
    }

    /// <summary>https://html.spec.whatwg.org/multipage/browsing-the-web.html#restore-scroll-position-data: scrolls the viewport to the saved position of the entry.</summary>
    internal void RestoreScrollPositionData(SessionHistoryEntry entry)
    {
        var document = Document;
        if (!ReferenceEquals(entry.Document, document) || entry.ScrollPositionData is not { } position || document.LayoutEngineOrNull is not { } engine)
            return;

        // A document that was never laid out is at the scroll position 0 (a pending scroll to a fragment is canceled)
        if (!engine.IsLayoutRequested)
        {
            engine.CancelPendingScrollIntoView();
            if (position == Css.Layout.PhysicalOffset.Zero)
                return;
        }

        if (engine.EnsureLayout() is not null)
        {
            _ = engine.PerformScroll(engine.ViewportScrollState, position, ScrollBehavior.Auto, document.DocumentElement);
        }
    }

    /// <summary>https://html.spec.whatwg.org/multipage/document-sequences.html#nav-traversable (the top-level traversable).</summary>
    internal BrowsingContext Traversable => Top;

    /// <summary>
    /// Gets the session history entries of the navigable (https://html.spec.whatwg.org/multipage/browsing-the-web.html#getting-session-history-entries):
    /// the entries of the traversable, or the entries of the nested history of the navigable, or null when the navigable is
    /// not part of the session history of its traversable (e.g. it was destroyed).
    /// </summary>
    internal List<SessionHistoryEntry>? GetSessionHistoryEntries()
    {
        var traversable = Traversable;
        if (ReferenceEquals(traversable, this))
            return _sessionHistory;

        var documentStates = new List<DocumentState>();
        foreach (var entry in traversable._sessionHistory)
        {
            if (!documentStates.Contains(entry.DocumentState))
            {
                documentStates.Add(entry.DocumentState);
            }
        }

        for (var i = 0; i < documentStates.Count; i++)
        {
            foreach (var nestedHistory in documentStates[i].NestedHistories)
            {
                if (ReferenceEquals(nestedHistory.Navigable, this))
                    return nestedHistory.Entries;

                foreach (var entry in nestedHistory.Entries)
                {
                    if (!documentStates.Contains(entry.DocumentState))
                    {
                        documentStates.Add(entry.DocumentState);
                    }
                }
            }
        }

        return null;
    }

    /// <summary>The lists of entries of the traversable and of all the nested histories (https://html.spec.whatwg.org/multipage/browsing-the-web.html#clear-the-forward-session-history).</summary>
    private IEnumerable<List<SessionHistoryEntry>> GetAllEntryLists()
    {
        var entryLists = new List<List<SessionHistoryEntry>> { _sessionHistory };
        var documentStates = new HashSet<DocumentState>();
        for (var i = 0; i < entryLists.Count; i++)
        {
            yield return entryLists[i];
            foreach (var entry in entryLists[i])
            {
                if (!documentStates.Add(entry.DocumentState))
                    continue;

                foreach (var nestedHistory in entry.DocumentState.NestedHistories)
                {
                    entryLists.Add(nestedHistory.Entries);
                }
            }
        }
    }

    /// <summary>https://html.spec.whatwg.org/multipage/browsing-the-web.html#clear-the-forward-session-history (of the traversable).</summary>
    /// <param name="pushedEntry">
    /// The entry that a navigation is about to add at the next step. During a traversal that has not loaded its document yet, the
    /// entries of the displayed documents are after the current step. When a displayed document pushes a same-document entry, the
    /// entries of its child navigables are still displayed with the new entry: as in Chromium, they are kept and get its step (the
    /// specification removes them, so the child navigables would have no entry to go back to).
    /// </param>
    private void ClearForwardSessionHistory(SessionHistoryEntry pushedEntry)
    {
        var step = CurrentStep;
        HashSet<SessionHistoryEntry>? displayedEntries = null;
        AddDisplayedForwardEntries(pushedEntry.DocumentState);
        void AddDisplayedForwardEntries(DocumentState documentState)
        {
            foreach (var nestedHistory in documentState.NestedHistories)
            {
                var displayedEntry = nestedHistory.Navigable.ActiveEntry;
                if (nestedHistory.Navigable.IsDestroyed)
                    continue;

                if (displayedEntry.Step > step && nestedHistory.Entries.Contains(displayedEntry))
                {
                    displayedEntry.Step = step + 1;
                    (displayedEntries ??= new(ReferenceEqualityComparer.Instance)).Add(displayedEntry);
                }

                AddDisplayedForwardEntries(displayedEntry.DocumentState);
            }
        }

        bool IsRemoved(SessionHistoryEntry entry) => entry.Step > step && displayedEntries?.Contains(entry) is not true;
        List<SessionHistoryEntry>? removedEntries = null;
        foreach (var entryList in GetAllEntryLists().ToList())
        {
            foreach (var entry in entryList)
            {
                if (IsRemoved(entry))
                {
                    (removedEntries ??= []).Add(entry);
                }
            }

            entryList.RemoveAll(IsRemoved);
        }

        if (removedEntries is null)
            return;

        OnSessionHistoryEntriesRemoved(removedEntries);
    }

    /// <summary>
    /// As in the browsers (Chromium and Firefox keep 50 entries), the oldest steps of the session history of the traversable
    /// are removed when it has more than <see cref="MaxSessionHistorySteps"/> steps: each list of entries keeps the entry of
    /// the oldest kept step, which gets that step, and the entries before it are removed.
    /// </summary>
    private void RemoveOldestSessionHistorySteps()
    {
        var steps = GetAllUsedHistorySteps();
        if (steps.Count <= MaxSessionHistorySteps)
            return;

        var oldestStep = steps[^MaxSessionHistorySteps];
        List<SessionHistoryEntry>? removedEntries = null;
        foreach (var entryList in GetAllEntryLists().ToList())
        {
            SessionHistoryEntry? oldestEntry = null;
            foreach (var entry in entryList)
            {
                if (entry.Step >= 0 && entry.Step <= oldestStep && (oldestEntry is null || entry.Step > oldestEntry.Step))
                {
                    oldestEntry = entry;
                }
            }

            if (oldestEntry is null)
                continue;

            var keptStep = oldestEntry.Step;
            foreach (var entry in entryList)
            {
                if (entry.Step >= 0 && entry.Step < keptStep)
                {
                    (removedEntries ??= []).Add(entry);
                }
            }

            entryList.RemoveAll(entry => entry.Step >= 0 && entry.Step < keptStep);
            oldestEntry.Step = oldestStep;
        }

        if (removedEntries is not null)
        {
            OnSessionHistoryEntriesRemoved(removedEntries);
        }
    }

    /// <summary>Entries were removed from the session history of the traversable.</summary>
    private void OnSessionHistoryEntriesRemoved(List<SessionHistoryEntry> removedEntries)
    {
        // The documents of the removed entries are evicted from the back/forward cache
        PruneBackForwardCache();

        // The navigation API entries of the other navigables whose forward entries are removed are disposed (e.g. a push in a
        // child navigable removes the forward entries of its parent). The specification only updates the History object of the
        // navigables that do not change; the browsers also update their entry list and fire the dispose events. The
        // navigable that navigates updates its own entry list.
        foreach (var navigable in GetDescendantNavigables().Prepend(this).ToList())
        {
            if (navigable.Document.RelevantWindow?.NavigationIfCreated is { } navigation && navigation.HasEntryOf(removedEntries))
            {
                navigable.Document.QueueGlobalTask(() => navigation.DisposeEntriesRemovedFromSessionHistory(removedEntries));
            }
        }
    }

    /// <summary>https://html.spec.whatwg.org/multipage/browsing-the-web.html#getting-all-used-history-steps (of the traversable): the sorted steps.</summary>
    internal List<int> GetAllUsedHistorySteps()
    {
        var steps = new SortedSet<int>();
        foreach (var entryList in GetAllEntryLists())
        {
            foreach (var entry in entryList)
            {
                if (entry.Step >= 0)
                {
                    steps.Add(entry.Step);
                }
            }
        }

        return [.. steps];
    }

    /// <summary>https://html.spec.whatwg.org/multipage/browsing-the-web.html#getting-the-used-step (of the traversable): the greatest used step less than or equal to <paramref name="step"/>.</summary>
    private int GetUsedStep(int step)
    {
        var result = 0;
        foreach (var usedStep in GetAllUsedHistorySteps())
        {
            if (usedStep <= step)
            {
                result = usedStep;
            }
        }

        return result;
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/browsing-the-web.html#getting-the-history-object-length-and-index: the length and
    /// the index of the History object of the documents of the traversable.
    /// </summary>
    internal (int Length, int Index) GetHistoryObjectLengthAndIndex()
    {
        var traversable = Traversable;
        var steps = traversable.GetAllUsedHistorySteps();
        var index = steps.IndexOf(traversable.CurrentStep);
        if (index < 0)
        {
            index = Math.Max(0, steps.FindLastIndex(step => step < traversable.CurrentStep));
        }

        return (steps.Count, index);
    }

    /// <summary>https://html.spec.whatwg.org/multipage/browsing-the-web.html#getting-the-target-history-entry: the entry of the navigable with the greatest step less than or equal to <paramref name="step"/>.</summary>
    internal SessionHistoryEntry? GetTargetHistoryEntry(int step)
    {
        SessionHistoryEntry? result = null;
        foreach (var entry in GetSessionHistoryEntries() ?? [])
        {
            if (entry.Step <= step && (result is null || entry.Step >= result.Step))
            {
                result = entry;
            }
        }

        return result;
    }

    /// <summary>
    /// Adds the entry of a navigation to the session history of the navigable
    /// (https://html.spec.whatwg.org/multipage/browsing-the-web.html#finalize-a-cross-document-navigation and
    /// https://html.spec.whatwg.org/multipage/browsing-the-web.html#finalize-a-same-document-navigation): a "push" clears the
    /// forward session history and gets the next step, a "replace" takes the place and the step of the active entry. The
    /// entry becomes the active entry.
    /// </summary>
    /// <remarks>
    /// The entry of a same-document navigation (a fragment navigation, pushState()) becomes the active entry immediately, but
    /// it is added to the session history after the traversals queued before it computed their target step
    /// (https://html.spec.whatwg.org/multipage/browsing-the-web.html#sync-navigations-jump-queue).
    /// </remarks>
    private void AddSessionHistoryEntry(SessionHistoryEntry entry, NavigationHistoryBehavior historyHandling, bool isSameDocument = false)
    {
        var traversable = Traversable;
        var entryToReplace = historyHandling == NavigationHistoryBehavior.Replace ? ActiveEntry : null;
        if (isSameDocument && traversable._pendingTraversals > 0)
        {
            SetActiveEntryOfSameDocument();
            traversable._pendingSynchronousNavigations.Add(() =>
            {
                if (ReferenceEquals(ActiveEntry, entry))
                {
                    FinalizeNavigation(entry, entryToReplace);
                }
            });
            return;
        }

        FinalizeNavigation(entry, entryToReplace);
        if (isSameDocument)
        {
            SetActiveEntryOfSameDocument();
        }
        else
        {
            SetActiveEntry(entry);
        }

        // A traversal that loads the document of its entry goes on: the current entry stays the one of the traversal
        void SetActiveEntryOfSameDocument()
        {
            var traversalEntry = IsTraversalLoadingDocument ? CurrentEntry : null;
            SetActiveEntry(entry);
            CurrentEntry = traversalEntry ?? entry;
        }
    }

    private void FinalizeNavigation(SessionHistoryEntry entry, SessionHistoryEntry? entryToReplace)
    {
        // The current step of an ongoing traversal is already the one of its entry, but the entry of a same-document navigation
        // comes after the one of the active document (https://html.spec.whatwg.org/multipage/browsing-the-web.html#sync-navigations-jump-queue)
        var traversable = Traversable;
        if (entryToReplace is null && IsTraversalLoadingDocument && traversable._lastTraversal is { } traversal && ReferenceEquals(traversal.Navigable, this) && traversal.Step == traversable.CurrentStep)
        {
            // The new entry removes the forward entries: a traversal to one of them ends
            if (traversal.Step > traversal.PreviousStep)
            {
                AbandonOngoingTraversal();
                CancelOngoingNavigation(informNavigationApi: false);
                AddEntry();
                return;
            }

            traversable.CurrentStep = traversal.PreviousStep;
            AddEntry();
            traversable._lastTraversal = traversal with { PreviousStep = traversable.CurrentStep };
            traversable.CurrentStep = traversal.Step;
        }
        else
        {
            AddEntry();
        }

        void AddEntry()
        {
            var entries = GetSessionHistoryEntries();
            if (entryToReplace is null || entries is null || entries.IndexOf(entryToReplace) is not (>= 0 and var index))
            {
                traversable.ClearForwardSessionHistory(entry);
                entry.Step = traversable.CurrentStep + 1;
                entries?.Add(entry);
                traversable.CurrentStep = entry.Step;
                traversable.RemoveOldestSessionHistorySteps();
            }
            else
            {
                entries[index] = entry;
                entry.Step = entryToReplace.Step;

                // https://html.spec.whatwg.org/multipage/browsing-the-web.html#finalize-a-cross-document-navigation, step 9.3: the
                // navigation API key of a same-origin replacement is kept
                if (entry.DocumentState.Origin is { } origin && entryToReplace.DocumentState.Origin is { } replacedOrigin && OriginRecord.IsSameOrigin(origin, replacedOrigin))
                {
                    entry.NavigationApiKey = entryToReplace.NavigationApiKey;
                }
            }
        }
    }

    /// <summary>The number of traversals queued (whose target step is not computed yet), of the traversable.</summary>
    private int _pendingTraversals;

    /// <summary>The same-document navigations to add to the session history once the pending traversals computed their target step.</summary>
    private readonly List<Action> _pendingSynchronousNavigations = [];

    private void FlushSynchronousNavigations()
    {
        while (_pendingSynchronousNavigations.Count > 0)
        {
            var navigation = _pendingSynchronousNavigations[0];
            _pendingSynchronousNavigations.RemoveAt(0);
            navigation();
        }
    }

    /// <summary>
    /// The initial entry of the session history (https://html.spec.whatwg.org/multipage/document-sequences.html#creating-a-new-top-level-traversable):
    /// the step 0 of a top-level traversable. The initial entry of a child navigable is added to the document state of the
    /// active entry of its parent by <see cref="AddChildNavigableHistory"/>.
    /// </summary>
    private void SetInitialSessionHistoryEntry(SessionHistoryEntry entry)
    {
        SetActiveEntry(entry);
        if (Parent is null)
        {
            entry.Step = 0;
            _sessionHistory.Add(entry);
        }
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/document-sequences.html#create-a-new-child-navigable, step 12: the initial entry
    /// of the child navigable gets the step of the first entry of the document state of its parent, and its nested history
    /// is added to that document state.
    /// </summary>
    private void AddChildNavigableHistory()
    {
        var parent = Parent!;
        var parentDocumentState = parent.ActiveEntry.DocumentState;
        var parentEntries = parent.GetSessionHistoryEntries() ?? [];
        var firstEntry = parentEntries.Find(entry => ReferenceEquals(entry.DocumentState, parentDocumentState));
        ActiveEntry.Step = firstEntry?.Step ?? parent.ActiveEntry.Step;
        var nestedHistory = new NestedHistory(this);
        nestedHistory.Entries.Add(ActiveEntry);
        parentDocumentState.NestedHistories.Add(nestedHistory);
    }

    /// <summary>
    /// The nested histories of a document loaded again by a traversal (https://github.com/whatwg/html/issues/12872, as in the
    /// browsers): a child navigable created while the document is loading takes over the nested history of the child navigable
    /// of the previous document that was created at the same place (the first one not taken over, whose container has the same
    /// type), so that the session history keeps a single nested history per container. For a traversal, the child navigable
    /// then restores the entry of the nested history at the current step (<see cref="RestoreNestedHistoryEntry"/>) instead of
    /// loading the URL of its container, unless it is an about:blank entry. For a reload (or an about:blank entry), it loads
    /// the URL of its container, and its initial entry takes the place of the entry at the current step.
    /// </summary>
    /// <returns>Whether the navigable took over a nested history (else a new nested history must be added).</returns>
    internal bool TryTakeOverNestedHistory()
    {
        if (Parent is not { } parent || Container is not (HtmlIFrameElement or HtmlFrameElement) || Container.NodeDocument is not { ReadyState: not DocumentReadyState.Complete } containerDocument)
            return false;

        var documentState = parent.ActiveEntry.DocumentState;
        if (documentState.NestedHistoriesToTakeOver is not { } candidates || !ReferenceEquals(documentState.Document, containerDocument))
            return false;

        var localName = Container.LocalName;
        var index = candidates.FindIndex(nestedHistory => nestedHistory.Navigable is { IsDestroyed: true, Container: { } previousContainer } && previousContainer.LocalName == localName && documentState.NestedHistories.Contains(nestedHistory));
        if (index < 0)
            return false;

        var nestedHistory = candidates[index];
        candidates.RemoveAt(index);
        if (candidates.Count == 0)
        {
            documentState.NestedHistoriesToTakeOver = null;
        }

        var traversable = Traversable;
        SessionHistoryEntry? target = null;
        foreach (var entry in nestedHistory.Entries)
        {
            if (entry.Step <= traversable.CurrentStep && (target is null || entry.Step >= target.Step))
            {
                target = entry;
            }
        }

        if (target is null)
            return false;

        nestedHistory.Navigable = this;
        // As in the browsers, an about:blank entry is not loaded again: the child navigable keeps its initial about:blank
        // document, which is created synchronously (WPT iframe-history-restore-about-blank.tentative.html)
        if (documentState.RestoresNestedHistories && !target.DocumentState.IsInitialAboutBlank && !MatchesAboutBlank(target.Url))
        {
            CurrentEntry = target;
            _nestedHistoryEntryToRestore = target;
        }
        else
        {
            ActiveEntry.Step = target.Step;
            nestedHistory.Entries[nestedHistory.Entries.IndexOf(target)] = ActiveEntry;
        }

        return true;
    }

    /// <summary>The entry of the nested history that the navigable took over, which its container restores instead of loading its URL, or null.</summary>
    private SessionHistoryEntry? _nestedHistoryEntryToRestore;

    /// <summary>
    /// Loads the document of the entry of the nested history that the navigable took over (<see cref="TryTakeOverNestedHistory"/>),
    /// when its container is inserted: the load delays the load event of the container document.
    /// </summary>
    /// <returns>Whether the entry is restored (the container does not load its URL).</returns>
    internal bool RestoreNestedHistoryEntry()
    {
        if (_nestedHistoryEntryToRestore is not { } entry)
            return false;

        _nestedHistoryEntryToRestore = null;
        if (!ReferenceEquals(CurrentEntry, entry))
            return false;

        Navigate(entry.Url, Document, NavigationHistoryBehavior.Replace, entry.DocumentState.SrcdocResource, initialInsertion: true, traversalEntry: entry);
        return true;
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/document-sequences.html#destroy-a-child-navigable, steps 6 to 8: the nested
    /// history of the navigable is removed from the document state of the active entry of its parent, and the current step of
    /// the traversable becomes a used step.
    /// </summary>
    private void RemoveChildNavigableHistory()
    {
        if (Parent is not { } parent)
            return;

        parent.ActiveEntry.DocumentState.NestedHistories.RemoveAll(nestedHistory => ReferenceEquals(nestedHistory.Navigable, this));

        // https://html.spec.whatwg.org/multipage/browsing-the-web.html#update-for-navigable-creation/destruction
        var traversable = parent.Traversable;
        traversable.CurrentStep = traversable.GetUsedStep(traversable.CurrentStep);
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/browsing-the-web.html#traverse-the-history-by-a-delta: the traversable applies the
    /// step at <paramref name="delta"/> of its current step in the used steps.
    /// </summary>
    /// <param name="delta">The delta.</param>
    /// <param name="sourceDocument">The document that initiated the traversal (its navigable must be allowed to navigate the navigables that change), or null.</param>
    internal void TraverseByDelta(int delta, Document? sourceDocument = null)
    {
        var sourceNavigable = sourceDocument?.BrowsingContext;
        var sourceFlags = sourceDocument?.ActiveSandboxingFlags ?? SandboxingFlags.None;
        var hasTransientActivation = sourceDocument?.RelevantWindow?.HasTransientActivation ?? false;
        var traversable = Traversable;
        traversable.QueueSessionHistoryTraversal(() =>
        {
            // As in Chromium and Firefox, a traversal is ignored while a previous traversal is loading the document of the
            // top-level traversable (e.g. the second of two history.go() calls of the same task), instead of being applied from
            // the step of the previous one. The traversals of the child navigables are applied one after the other, as specified.
            if (traversable._isTraversalOngoing)
            {
                traversable.FlushSynchronousNavigations();
                return;
            }

            // The same-document navigations done after the traversal was queued are added to the session history after the
            // target step is computed, and before it is applied
            var steps = traversable.GetAllUsedHistorySteps();
            var targetIndex = steps.IndexOf(traversable.CurrentStep) + delta;
            traversable.FlushSynchronousNavigations();
            if (targetIndex < 0 || targetIndex >= steps.Count)
                return;

            traversable.ApplyTraverseHistoryStep(steps[targetIndex], navigable => sourceNavigable is null || Sandboxing.IsAllowedToNavigate(sourceNavigable, navigable, sourceFlags, hasTransientActivation), sourceDocument: sourceDocument);
        }, flushSynchronousNavigations: false);
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/document-sequences.html#tn-append-session-history-traversal-steps (of the
    /// traversable): the steps run in a task of the event loop, after the same-document navigations done in the meantime
    /// are added to the session history (unless the steps do it themselves).
    /// </summary>
    internal void QueueSessionHistoryTraversal(Action steps, bool flushSynchronousNavigations = true)
    {
        var traversable = Traversable;
        traversable._pendingTraversals++;
        void Run()
        {
            traversable._pendingTraversals--;
            if (traversable.IsDestroyed)
                return;

            if (flushSynchronousNavigations)
            {
                traversable.FlushSynchronousNavigations();
            }

            steps();
        }

        QueueTask(() =>
        {
            // The steps of the session history traversal queue run one after the other: they wait for the documents of the
            // previous traversal to be updated (e.g. a traversal started by the navigate event of another traversal)
            if (traversable._pendingHistoryStepUpdates > 0 || traversable._waitingTraversals.Count > 0)
            {
                traversable._waitingTraversals.Enqueue(Run);
                return;
            }

            Run();
        });
    }

    /// <summary>The number of documents that a traversal of the traversable still has to update (same-document entries, updated by a task).</summary>
    private int _pendingHistoryStepUpdates;

    /// <summary>The session history traversal steps that wait for the previous traversal to update its documents.</summary>
    private readonly Queue<Action> _waitingTraversals = new();

    /// <summary>A document of a traversal is updated: the waiting session history traversal steps run, by a task, once all are.</summary>
    private void OnHistoryStepUpdateCompleted()
    {
        _pendingHistoryStepUpdates--;
        if (_pendingHistoryStepUpdates > 0 || _waitingTraversals.Count == 0)
            return;

        QueueTask(() =>
        {
            while (_pendingHistoryStepUpdates == 0 && _waitingTraversals.TryDequeue(out var traversal))
            {
                traversal();
            }
        });
    }

    /// <summary>
    /// The ongoing traversal does not load the document of its entry (the user stops it or navigates, its response is a
    /// download...): as in the browsers, the session history stays at the entry of the active document. Nothing changes for a
    /// reload, nor for a traversal whose document is becoming the active document.
    /// </summary>
    private void AbandonOngoingTraversal()
    {
        if (!IsTraversalLoadingDocument)
            return;

        CurrentEntry = ActiveEntry;
        var traversable = Traversable;
        if (traversable._lastTraversal is { } traversal && ReferenceEquals(traversal.Navigable, this) && traversal.Step == traversable.CurrentStep)
        {
            traversable.CurrentStep = traversal.PreviousStep;
            traversable._lastTraversal = null;
        }
    }

    /// <summary>
    /// Whether the last traversal changes no other navigable: it can be abandoned when the page reloads the document or navigates to a
    /// <c>javascript:</c> URL. The other navigables of a traversal would already show the entries of its step: as in Chromium, it goes on.
    /// </summary>
    private bool IsOnlyNavigableOfTraversal => Traversable._lastTraversal is { } traversal && ReferenceEquals(traversal.Navigable, this);

    /// <summary>Whether the ongoing traversal of the navigable is loading the document of another entry than the active one.</summary>
    private bool IsTraversalLoadingDocument => _isTraversalOngoing && !_isTraversalCommitting && !ReferenceEquals(CurrentEntry, ActiveEntry);

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/browsing-the-web.html#resume-applying-the-traverse-history-step: the traversal
    /// of a navigate event that intercepted it is applied without firing the navigate event again.
    /// </summary>
    internal void ResumeApplyingTraverseHistoryStep(int step, UserNavigationInvolvement userInvolvement) => ApplyTraverseHistoryStep(step, isAllowedToNavigate: null, checkForCancelation: false, userInvolvement);

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/browsing-the-web.html#getting-session-history-entries-for-the-navigation-api:
    /// the entries of the navigable around <paramref name="entry"/> that are same origin with it.
    /// </summary>
    internal List<SessionHistoryEntry> GetSessionHistoryEntriesForNavigationApi(SessionHistoryEntry entry)
    {
        var rawEntries = GetSessionHistoryEntries() ?? [];
        var startingIndex = rawEntries.IndexOf(entry);
        if (startingIndex < 0)
            return [entry];

        var result = new List<SessionHistoryEntry> { entry };
        var startingOrigin = entry.DocumentState.Origin;
        bool IsSameOrigin(SessionHistoryEntry other) => startingOrigin is not null && other.DocumentState.Origin is { } origin && OriginRecord.IsSameOrigin(origin, startingOrigin);
        for (var i = startingIndex - 1; i >= 0 && IsSameOrigin(rawEntries[i]); i--)
        {
            result.Insert(0, rawEntries[i]);
        }

        for (var i = startingIndex + 1; i < rawEntries.Count && IsSameOrigin(rawEntries[i]); i++)
        {
            result.Add(rawEntries[i]);
        }

        return result;
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/browsing-the-web.html#apply-the-history-step for a traversal (of the traversable):
    /// the navigables whose current entry changes get their target entry. A same-document entry is activated by a task (its
    /// document fires popstate and hashchange); the document of an entry of another document is restored from the
    /// back/forward cache, or loaded again when it was not kept, and becomes the document of the entry.
    /// </summary>
    /// <param name="step">The step.</param>
    /// <param name="isAllowedToNavigate">Whether the initiator of the traversal can navigate a navigable: the traversal is canceled when it would change a navigable it cannot navigate.</param>
    /// <param name="checkForCancelation">Whether the navigate event of the traversable is fired (it can cancel or intercept the traversal).</param>
    /// <param name="userInvolvement">The user navigation involvement.</param>
    /// <param name="sourceDocument">
    /// The document that initiated the traversal (the source document of its source snapshot params), or null for the active
    /// document of each navigable: the navigations that load the documents of the entries use its navigational prefetches.
    /// </param>
    internal HistoryStepResult ApplyTraverseHistoryStep(int step, Func<BrowsingContext, bool>? isAllowedToNavigate = null, bool checkForCancelation = true, UserNavigationInvolvement userInvolvement = UserNavigationInvolvement.None, Document? sourceDocument = null)
    {
        var targetStep = GetUsedStep(step);
        var changingNavigables = new List<(BrowsingContext Navigable, SessionHistoryEntry Entry)>();
        var navigablesToCheck = new List<BrowsingContext> { this };
        for (var i = 0; i < navigablesToCheck.Count; i++)
        {
            var navigable = navigablesToCheck[i];
            if (navigable.GetTargetHistoryEntry(targetStep) is not { } targetEntry)
                continue;

            if (!ReferenceEquals(targetEntry, navigable.CurrentEntry))
            {
                changingNavigables.Add((navigable, targetEntry));
            }

            // The child navigables are checked when the document of the navigable does not change
            if (ReferenceEquals(targetEntry.Document, navigable.Document))
            {
                navigablesToCheck.AddRange(navigable.Children);
            }
        }

        // https://html.spec.whatwg.org/multipage/browsing-the-web.html#apply-the-history-step, step 2: "initiator-disallowed"
        if (isAllowedToNavigate is not null && changingNavigables.Exists(change => !isAllowedToNavigate(change.Navigable)))
            return HistoryStepResult.InitiatorDisallowed;

        // https://html.spec.whatwg.org/multipage/browsing-the-web.html#checking-if-unloading-is-canceled: the navigate event of
        // the traversable, for a same-origin entry, which can cancel or intercept the traversal
        var isBeforeUnloadFiredAtTraversable = false;
        if (checkForCancelation && changingNavigables.Find(change => ReferenceEquals(change.Navigable, this)) is { Entry: { } traversableTarget }
            && traversableTarget.DocumentState.Origin is { } targetOrigin && CurrentEntry.DocumentState.Origin is { } currentOrigin && OriginRecord.IsSameOrigin(targetOrigin, currentOrigin)
            && Document.RelevantWindow is { } traversableWindow)
        {
            // "Because we want beforeunload events to fire before navigate events, this means we need to fire beforeunload for
            // traversable here (if applicable)"
            // A traversal whose unloading is canceled by the user is canceled (the specification returns "canceled-by-beforeunload",
            // which the navigation API handles as a traversal canceled by the navigate event)
            if (!ReferenceEquals(traversableTarget.Document, Document))
            {
                isBeforeUnloadFiredAtTraversable = true;
                if (FireBeforeUnload())
                    return HistoryStepResult.CanceledByNavigate;
            }

            if (!IsDestroyed && ReferenceEquals(traversableWindow.Document, Document) && !traversableWindow.Navigation.FireTraverseNavigateEvent(traversableTarget, userInvolvement))
                return HistoryStepResult.CanceledByNavigate;
        }

        // The beforeunload event of the other documents that the traversal unloads is fired before the navigate events of
        // their navigables (the navigations that load the entries do not fire it again)
        foreach (var (navigable, targetEntry) in changingNavigables)
        {
            if (!navigable.IsDestroyed && !ReferenceEquals(targetEntry.Document, navigable.Document) && !(isBeforeUnloadFiredAtTraversable && ReferenceEquals(navigable, this)) && navigable.FireBeforeUnload())
                return HistoryStepResult.CanceledByNavigate;
        }

        // The traversal can replace one that is still loading its document: the step to restore is the one of the active document
        _lastTraversal = changingNavigables is [var (changingNavigable, _)]
            ? (changingNavigable, changingNavigable.IsTraversalLoadingDocument && _lastTraversal is { } replaced && ReferenceEquals(replaced.Navigable, changingNavigable) && replaced.Step == CurrentStep ? replaced.PreviousStep : CurrentStep, targetStep)
            : null;
        CurrentStep = targetStep;
        foreach (var (navigable, targetEntry) in changingNavigables)
        {
            if (navigable.IsDestroyed)
                continue;

            // https://html.spec.whatwg.org/multipage/browsing-the-web.html#apply-the-history-step, step 12.3: the ongoing
            // navigation becomes "traversal", which cancels the navigation in progress (the ongoing navigate event of a
            // cross-document traversal is not aborted)
            var displayedEntry = navigable.ActiveEntry;
            navigable.CurrentEntry = targetEntry;
            navigable.CancelOngoingNavigation(informNavigationApi: false);
            if (!ReferenceEquals(targetEntry.Document, navigable.Document) && navigable.Document.RelevantWindow?.NavigationIfCreated is { } previousNavigation)
            {
                previousNavigation.ClearOngoingNavigation();
            }

            // The navigate event of the other navigables (not cancelable)
            if (!ReferenceEquals(navigable, this) && !ReferenceEquals(targetEntry, displayedEntry) && targetEntry.DocumentState.Origin is { } entryOrigin && displayedEntry.DocumentState.Origin is { } displayedOrigin && OriginRecord.IsSameOrigin(entryOrigin, displayedOrigin)
                && navigable.Document.RelevantWindow is { } navigableWindow)
            {
                navigableWindow.Navigation.FireTraverseNavigateEvent(targetEntry, userInvolvement);
            }

            if (ReferenceEquals(targetEntry.Document, navigable.Document))
            {
                var document = navigable.Document;
                _pendingHistoryStepUpdates++;
                QueueTask(() =>
                {
                    try
                    {
                        if (!document.IsFullyActive || navigable.IsDestroyed || !ReferenceEquals(targetEntry.Document, navigable.Document))
                            return;

                        navigable.SavePersistedState(navigable.ActiveEntry);
                        navigable.ActiveEntry = targetEntry;
                        navigable.Document.SetUrl(targetEntry.Url);
                        navigable.UpdateDocumentForHistoryStepApplication(navigable.Document, targetEntry, NavigationType.Traverse);
                    }
                    finally
                    {
                        OnHistoryStepUpdateCompleted();
                    }
                });
            }
            else
            {
                // The load starts after the tasks of the previous traversals (the traversals are processed in order). The
                // other navigations of the navigable are ignored until the traversal completes.
                navigable._isTraversalOngoing = true;
                navigable.Document.QueueGlobalTask(() =>
                {
                    if (!navigable.IsDestroyed && ReferenceEquals(navigable.CurrentEntry, targetEntry))
                    {
                        // The document of the entry is in the back/forward cache: it becomes the active document again
                        if (navigable.IsInBackForwardCache(targetEntry))
                        {
                            navigable.RestoreFromBackForwardCache(targetEntry);
                            return;
                        }

                        navigable._beforeUnloadFiredForEntry = targetEntry;
                        navigable._traversalPrefetchSource = sourceDocument is null ? null : (targetEntry, sourceDocument);
                        try
                        {
                            navigable.Navigate(targetEntry.Url, navigable.Document, NavigationHistoryBehavior.Replace, targetEntry.DocumentState.SrcdocResource, postResource: targetEntry.DocumentState.PostResource, traversalEntry: targetEntry);
                        }
                        finally
                        {
                            navigable._beforeUnloadFiredForEntry = null;
                        }
                    }
                });
            }
        }

        return HistoryStepResult.Applied;
    }
}
