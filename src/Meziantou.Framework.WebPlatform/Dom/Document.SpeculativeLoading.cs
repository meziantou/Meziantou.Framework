using Meziantou.Framework.WebPlatform.Html;
using Meziantou.Framework.WebPlatform.Urls;

namespace Meziantou.Framework.WebPlatform.Dom;

// Speculative loading (https://html.spec.whatwg.org/multipage/speculative-loading.html): the speculation rule sets of the
// document, and the candidates that they select ("consider speculative loads").
public partial class Document
{
    /// <summary>How long the pointer stays over a hyperlink before its "moderate" candidates are enacted.</summary>
    private static readonly TimeSpan ModerateHoverDelay = TimeSpan.FromMilliseconds(200);

    private bool _considerSpeculativeLoadsMicrotaskQueued;
    private List<(UrlRecord Url, SpeculationEagerness Eagerness)>? _linkInterests;
    private Element? _hoveredHyperlink;
    private List<HtmlScriptElement>? _speculationRulesScripts;
    private string? _speculationRulesBaseUrl;
    private int _speculationRulesDomVersion = -1;
    private int _speculationRuleSetsVersion;
    private SpeculativeLoads? _speculativeLoads;

    /// <summary>https://html.spec.whatwg.org/multipage/speculative-loading.html#document-sr-sets</summary>
    internal List<SpeculationRuleSet>? SpeculationRuleSets { get; private set; }

    /// <summary>The number of times the candidates of the speculation rules were computed (for the tests).</summary>
    internal int SpeculativeLoadComputationCount { get; private set; }

    /// <summary>https://wicg.github.io/nav-speculation/prefetch.html#document-prefetch-records (the prerender records included).</summary>
    internal List<PrefetchRecord>? PrefetchRecords { get; private set; }

    /// <summary>Whether a speculation rule set of the document has a document rule: the links of the document are candidates.</summary>
    private bool HasDocumentSpeculationRules
    {
        get
        {
            if (SpeculationRuleSets is not { } ruleSets)
                return false;

            foreach (var ruleSet in ruleSets)
            {
                if (ruleSet.PrefetchRules.Exists(static rule => rule.Predicate is not null) || ruleSet.PrerenderRules.Exists(static rule => rule.Predicate is not null))
                    return true;
            }

            return false;
        }
    }

    /// <summary>The script elements whose speculation rules are registered in the document.</summary>
    internal void AddSpeculationRulesScript(HtmlScriptElement script)
    {
        _speculationRulesBaseUrl ??= DocumentBaseUrl.Serialize();
        (_speculationRulesScripts ??= []).Add(script);
    }

    internal void RemoveSpeculationRulesScript(HtmlScriptElement script) => _speculationRulesScripts?.Remove(script);

    internal void AddSpeculationRuleSet(SpeculationRuleSet ruleSet)
    {
        (SpeculationRuleSets ??= []).Add(ruleSet);
        _speculationRuleSetsVersion++;
        ConsiderSpeculativeLoads();
    }

    internal void RemoveSpeculationRuleSet(SpeculationRuleSet ruleSet)
    {
        if (SpeculationRuleSets?.Remove(ruleSet) == true)
        {
            _speculationRuleSetsVersion++;
            ConsiderSpeculativeLoads();
        }
    }

    /// <summary>
    /// A hyperlink of the document changed (it was inserted or removed, or its <c>href</c>, <c>referrerpolicy</c> or
    /// <c>rel</c> attribute changed), or the base URL of the document changed: the links that the document rules select are
    /// considered again.
    /// </summary>
    internal void InvalidateSpeculationLinks()
    {
        if (SpeculationRuleSets is { Count: > 0 })
        {
            ConsiderSpeculativeLoads();
        }
    }

    /// <summary>
    /// The rendering of the document was updated: "when style recalculation would cause selector matching results to change,
    /// the user agent must consider speculative loads" (the selectors of the document rules, and whether the links are
    /// rendered). The links that are rendered are looked for by each rendering update of a document that has document rules, and
    /// the candidates are computed again when they changed.
    /// </summary>
    internal void ConsiderSpeculativeLoadsForRendering()
    {
        if (SpeculationRuleSets is not { Count: > 0 } || !IsFullyActive)
            return;

        // The base URL of the document is not known to have changed until it is read (e.g. a base element was inserted)
        if (_speculationRulesDomVersion != DomVersion || HasDocumentSpeculationRules)
        {
            InnerConsiderSpeculativeLoads();
        }
    }

    /// <summary>https://html.spec.whatwg.org/multipage/speculative-loading.html#consider-speculative-loads</summary>
    internal void ConsiderSpeculativeLoads()
    {
        if (BrowsingContext is not { Parent: null } || _considerSpeculativeLoadsMicrotaskQueued || EnvironmentEventLoop is not { } eventLoop)
            return;

        _considerSpeculativeLoadsMicrotaskQueued = true;
        eventLoop.QueueMicrotask(() =>
        {
            _considerSpeculativeLoadsMicrotaskQueued = false;
            InnerConsiderSpeculativeLoads();

            // The styles and the layout of a document with speculation rules are kept up to date by the rendering updates,
            // which consider the speculative loads again
            if (SpeculationRuleSets is { Count: > 0 } && IsFullyActive)
            {
                GetLayoutEngine().RequestRenderingUpdates();
            }
        });
    }

    /// <summary>https://html.spec.whatwg.org/multipage/speculative-loading.html#inner-consider-speculative-loads-steps</summary>
    private void InnerConsiderSpeculativeLoads()
    {
        var interests = _linkInterests;
        _linkInterests = null;
        if (!IsFullyActive || BrowsingContext is not { Parent: null } navigable || !navigable.Options.EffectiveFeatures.SpeculationRulesEnabled)
            return;

        // https://html.spec.whatwg.org/multipage/urls-and-fetching.html#dynamic-changes-to-base-urls: the rules of the script
        // elements are parsed again when the document base URL changed
        _speculationRulesDomVersion = DomVersion;
        if (_speculationRulesScripts is { Count: > 0 } scripts && DocumentBaseUrl.Serialize() is var baseUrl && baseUrl != _speculationRulesBaseUrl)
        {
            _speculationRulesBaseUrl = baseUrl;
            foreach (var script in scripts.ToArray())
            {
                script.UpdateSpeculationRules();
            }
        }

        if (SpeculationRuleSets is not { Count: > 0 } ruleSets)
        {
            _speculativeLoads = null;
            CancelRecordsNoLongerSpeculated([]);
            return;
        }

        // The links are gathered, then the candidates are computed again only when the rules or the selected links changed: the
        // rendering updates (e.g. the frames of an animation) usually change neither
        var previous = _speculativeLoads;
        var canPrerender = NavigationalPrefetch.CanPrerender(this);
        var hasDocumentRules = HasDocumentSpeculationRules;
        var hyperlinks = hasDocumentRules ? FindSpeculationHyperlinks(previous) : null;
        var links = hyperlinks?.Hyperlinks.FindAll(static link => link.Url is not null && FocusModel.IsBeingRendered(link.Element)) ?? [];
        SpeculativeLoads loads;
        if (previous is not null && previous.RuleSetsVersion == _speculationRuleSetsVersion && previous.CanPrerender == canPrerender && previous.Links.SequenceEqual(links)
            && (!previous.HasSelectors || (previous.DomVersion == DomVersion && previous.ElementStateVersion == ElementStateVersion)))
        {
            loads = previous;
            loads.Hyperlinks = hyperlinks;
        }
        else
        {
            loads = new SpeculativeLoads
            {
                RuleSetsVersion = _speculationRuleSetsVersion,
                CanPrerender = canPrerender,
                DomVersion = DomVersion,
                ElementStateVersion = ElementStateVersion,
                HasSelectors = hasDocumentRules && ruleSets.Exists(static ruleSet => ruleSet.PrefetchRules.Exists(static rule => rule.Predicate is { HasSelectors: true }) || ruleSet.PrerenderRules.Exists(static rule => rule.Predicate is { HasSelectors: true })),
                Hyperlinks = hyperlinks,
                Links = links,
                Candidates = GetSpeculativeLoadCandidates(ruleSets, links, canPrerender),
            };
            _speculativeLoads = loads;
            SpeculativeLoadComputationCount++;
            CancelRecordsNoLongerSpeculated(loads.Candidates);
        }

        // Without interest of the user, only the immediate candidates can be enacted
        if (interests is null && !loads.HasImmediateCandidates)
            return;

        foreach (var group in loads.Groups)
        {
            if (ShouldEnact(group[0], interests))
            {
                NavigationalPrefetch.Start(this, group[0], group);
            }
        }
    }

    /// <summary>The candidates of the rule sets: the URLs of the list rules, and the links that the document rules select.</summary>
    private static List<SpeculativeLoadCandidate> GetSpeculativeLoadCandidates(List<SpeculationRuleSet> ruleSets, List<SpeculationLink> links, bool canPrerender)
    {
        // The equal search variances share an instance, so that comparing the candidates does not compare their parameters
        var variances = new Dictionary<UrlSearchVariance, UrlSearchVariance>();
        var candidates = new List<SpeculativeLoadCandidate>();
        foreach (var ruleSet in ruleSets)
        {
            // The prerender rules are treated as prefetch rules when the navigable cannot prerender
            AddCandidates(ruleSet.PrefetchRules, isPrerender: false);
            AddCandidates(ruleSet.PrerenderRules, isPrerender: canPrerender);
        }

        return candidates;

        void AddCandidates(List<SpeculationRule> rules, bool isPrerender)
        {
            foreach (var rule in rules)
            {
                if (!variances.TryGetValue(rule.NoVarySearchHint, out var noVarySearchHint))
                {
                    noVarySearchHint = rule.NoVarySearchHint;
                    variances.Add(noVarySearchHint, noVarySearchHint);
                }

                foreach (var url in rule.Urls)
                {
                    candidates.Add(new SpeculativeLoadCandidate(url, rule, noVarySearchHint, rule.ReferrerPolicy, isPrerender));
                }

                if (rule.Predicate is not { } predicate)
                    continue;

                foreach (var link in links)
                {
                    if (predicate.Matches(link.Element, link.Url!))
                    {
                        // https://html.spec.whatwg.org/multipage/speculative-loading.html#compute-a-speculative-load-referrer-policy
                        var referrerPolicy = rule.ReferrerPolicy.Length > 0 ? rule.ReferrerPolicy : HyperlinkElementUtils.GetReferrerPolicy(link.Element);
                        candidates.Add(new SpeculativeLoadCandidate(link.Url!, rule, noVarySearchHint, referrerPolicy, isPrerender));
                    }
                }
            }
        }
    }

    /// <summary>Cancels and discards the prefetch records that no candidate still speculates (https://wicg.github.io/nav-speculation/prefetch.html#prefetch-record-still-being-speculated).</summary>
    private void CancelRecordsNoLongerSpeculated(List<SpeculativeLoadCandidate> candidates)
    {
        if (PrefetchRecords is not { Count: > 0 } records)
            return;

        var speculated = new HashSet<PrefetchRecordKey>();
        foreach (var candidate in candidates)
        {
            speculated.Add(candidate.GetRecordKey());
        }

        foreach (var record in records.ToArray())
        {
            if (!speculated.Contains(record.Key))
            {
                NavigationalPrefetch.CancelAndDiscard(this, record);
            }
        }
    }

    /// <summary>
    /// Whether the user agent enacts a candidate, according to its eagerness: an "immediate" candidate at once, an "eager"
    /// candidate when the pointer moves over a link to its URL, a "moderate" candidate when the pointer stays over the link
    /// for 200 ms, and a "conservative" candidate when a button of the pointer is pressed on the link.
    /// </summary>
    private static bool ShouldEnact(SpeculativeLoadCandidate candidate, List<(UrlRecord Url, SpeculationEagerness Eagerness)>? interests)
    {
        if (candidate.Eagerness == SpeculationEagerness.Immediate)
            return true;

        if (interests is null)
            return false;

        foreach (var (url, eagerness) in interests)
        {
            if (eagerness >= candidate.Eagerness && candidate.NoVarySearchHint.AreEquivalent(candidate.Url, url))
                return true;
        }

        return false;
    }

    /// <summary>
    /// The hyperlinks that https://html.spec.whatwg.org/multipage/speculative-loading.html#find-matching-links considers, whether
    /// they are rendered or not: the <c>a</c> and <c>area</c> elements with an <c>href</c> attribute. The hyperlinks that
    /// did not change since <paramref name="previous"/> keep their object.
    /// </summary>
    private SpeculationHyperlinks FindSpeculationHyperlinks(SpeculativeLoads? previous)
    {
        var baseUrl = DocumentBaseUrl.Serialize();
        var previousHyperlinks = previous?.Hyperlinks is { } candidate && candidate.BaseUrl == baseUrl && candidate.Encoding == Encoding ? candidate : null;
        if (previousHyperlinks is not null && previousHyperlinks.DomVersion == DomVersion)
            return previousHyperlinks;

        var hyperlinks = new List<SpeculationLink>();
        foreach (var node in ShadowIncludingInclusiveDescendants())
        {
            if (node is not Element element || element is not (HtmlAnchorElement or HtmlAreaElement) || element.GetAttributeValue("href") is not { } href)
                continue;

            var rel = element.GetAttributeValue("rel");
            var referrerPolicy = element.GetAttributeValue("referrerpolicy");
            if (previousHyperlinks is not null && hyperlinks.Count < previousHyperlinks.Hyperlinks.Count && previousHyperlinks.Hyperlinks[hyperlinks.Count] is var known
                && ReferenceEquals(known.Element, element) && known.Href == href && known.Rel == rel && known.ReferrerPolicy == referrerPolicy)
            {
                hyperlinks.Add(known);
                continue;
            }

            hyperlinks.Add(new SpeculationLink(element, href, rel, referrerPolicy, HyperlinkElementUtils.GetUrl(element) is { Scheme: "http" or "https" } url ? url : null));
        }

        return new SpeculationHyperlinks(DomVersion, baseUrl, Encoding, hyperlinks);
    }

    /// <summary>
    /// The pointer of the user moved over <paramref name="target"/> (or out of the document, when it is null): the user
    /// indicates interest in the hyperlink that contains it, for the eagerness heuristics.
    /// </summary>
    internal void OnPointerOverForSpeculation(Node? target)
    {
        if (SpeculationRuleSets is not { Count: > 0 })
            return;

        var link = FindHyperlink(target);
        if (ReferenceEquals(link, _hoveredHyperlink))
            return;

        _hoveredHyperlink = link;
        if (link is null || HyperlinkElementUtils.GetUrl(link) is not { } url)
            return;

        AddLinkInterest(url, SpeculationEagerness.Eager);
        EnvironmentEventLoop?.QueueTimer(ModerateHoverDelay, () =>
        {
            if (ReferenceEquals(_hoveredHyperlink, link) && link.IsConnected && HyperlinkElementUtils.GetUrl(link) is { } currentUrl)
            {
                AddLinkInterest(currentUrl, SpeculationEagerness.Moderate);
            }
        });
    }

    /// <summary>A button of the pointer of the user was pressed on <paramref name="target"/>: the "conservative" candidates of its hyperlink are enacted.</summary>
    internal void OnPointerDownForSpeculation(Node? target)
    {
        if (SpeculationRuleSets is not { Count: > 0 } || FindHyperlink(target) is not { } link || HyperlinkElementUtils.GetUrl(link) is not { } url)
            return;

        AddLinkInterest(url, SpeculationEagerness.Conservative);
    }

    private void AddLinkInterest(UrlRecord url, SpeculationEagerness eagerness)
    {
        (_linkInterests ??= []).Add((url, eagerness));
        ConsiderSpeculativeLoads();
    }

    private static Element? FindHyperlink(Node? target)
    {
        for (var node = target; node is not null; node = node.ParentNode ?? (node as ShadowRoot)?.Host)
        {
            if (node is Element element and (HtmlAnchorElement or HtmlAreaElement) && element.HasAttribute("href"))
                return element;
        }

        return null;
    }

    internal void AddPrefetchRecord(PrefetchRecord record) => (PrefetchRecords ??= []).Add(record);

    private List<Action>? _postPrerenderingActivationSteps;

    /// <summary>Whether the response of the document had <c>Supports-Loading-Mode: prerender-cross-origin-frames</c>: its cross-origin frames are loaded while it is prerendered.</summary>
    internal bool SupportsPrerenderingCrossOriginFrames { get; set; }

    /// <summary>
    /// Gets whether the document is prerendering: it is in a prerendering traversable, which is not shown, until a navigation
    /// activates it (https://wicg.github.io/nav-speculation/prerendering.html#dom-document-prerendering).
    /// </summary>
    /// <seealso href="https://wicg.github.io/nav-speculation/prerendering.html#dom-document-prerendering"/>
    [IdlMember("prerendering", "https://wicg.github.io/nav-speculation/prerendering.html#dom-document-prerendering")]
    public bool Prerendering => BrowsingContext is { } browsingContext && ReferenceEquals(browsingContext.Document, this) && browsingContext.Top.IsPrerendering;

    /// <summary>Gets or sets the event handler of the <c>prerenderingchange</c> event (the <c>onprerenderingchange</c> event handler attribute).</summary>
    /// <seealso href="https://wicg.github.io/nav-speculation/prerendering.html#dom-document-onprerenderingchange"/>
    [IdlMember("onprerenderingchange", "https://wicg.github.io/nav-speculation/prerendering.html#dom-document-onprerenderingchange")]
    public Action<Event>? OnPrerenderingChange
    {
        get => GetEventHandler("prerenderingchange");
        set => SetEventHandler("prerenderingchange", value);
    }

    /// <summary>
    /// Runs <paramref name="steps"/> now, or when the prerendering document is activated
    /// (https://wicg.github.io/nav-speculation/prerendering.html#delay-while-prerendering: the post-prerendering activation steps list).
    /// </summary>
    internal void RunAfterPrerendering(Action steps)
    {
        if (Prerendering)
        {
            (_postPrerenderingActivationSteps ??= []).Add(steps);
        }
        else
        {
            steps();
        }
    }

    /// <summary>
    /// https://wicg.github.io/nav-speculation/prerendering.html#delay-while-prerendering, for an operation that returns a
    /// promise: in a prerendering document, the operation starts when the document is activated.
    /// </summary>
    internal static Task DelayWhilePrerendering(GlobalScope? global, Func<Task> operation)
    {
        if (global is not Window { Document.Prerendering: true })
            return operation();

        return DelayWhilePrerendering(global, async () =>
        {
            await operation().ConfigureAwait(false);
            return true;
        });
    }

    /// <summary>
    /// https://wicg.github.io/nav-speculation/prerendering.html#delay-while-prerendering, for an operation that returns a
    /// promise of a value: in a prerendering document, the operation starts when the document is activated.
    /// </summary>
    internal static Task<T> DelayWhilePrerendering<T>(GlobalScope? global, Func<Task<T>> operation)
    {
        if (global is not Window { Document: { Prerendering: true } document })
            return operation();

        var completion = new TaskCompletionSource<T>();
        document.RunAfterPrerendering(() => _ = operation().ContinueWith(
            task =>
            {
                if (task.IsFaulted)
                {
                    completion.TrySetException(task.Exception.InnerExceptions);
                }
                else if (task.IsCanceled)
                {
                    completion.TrySetCanceled();
                }
                else
                {
                    completion.TrySetResult(task.Result);
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default));
        return completion.Task;
    }

    /// <summary>
    /// https://wicg.github.io/nav-speculation/prerendering.html#finalize-activation: runs the post-prerendering activation
    /// steps of the document, then fires <c>prerenderingchange</c>.
    /// </summary>
    internal void FinalizePrerenderingActivation()
    {
        var steps = _postPrerenderingActivationSteps;
        _postPrerenderingActivationSteps = null;
        if (steps is not null)
        {
            foreach (var step in steps)
            {
                step();
            }
        }

        FireEvent(new Event("prerenderingchange"));
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/speculative-loading.html#process-the-speculation-rules-header: the rule sets of
    /// the URLs of the header of a top-level document are fetched with CORS and added to its speculation rule sets. The responses
    /// whose status is not an ok status or whose MIME type is not <c>application/speculationrules+json</c> are ignored.
    /// </summary>
    internal void ProcessSpeculationRulesHeader(IReadOnlyList<KeyValuePair<string, string>> headers)
    {
        if (BrowsingContext is not { Parent: null, Options: { DocumentLoader: not null } options } || !options.EffectiveFeatures.SpeculationRulesEnabled
            || Infra.StructuredFields.GetList(headers, "Speculation-Rules") is not { } parsedList)
        {
            return;
        }

        foreach (var member in parsedList)
        {
            if (member.Item?.Value is not string item || UrlParser.Parse(item, DocumentBaseUrl) is not { } url)
                continue;

            QueueGlobalTask(() =>
            {
                if (!IsFullyActive)
                    return;

                var request = SubresourceFetching.CreateRequest(this, url, RequestDestination.SpeculationRules, cors: true, referrerPolicy: "", initiator: null);
                Fetching.Fetch(request, response =>
                {
                    if (response.IsNetworkError || response.Status is < 200 or > 299 || !IsFullyActive)
                        return;

                    if (HeaderList.ExtractMimeType(response.HeaderList) is not { Essence: "application/speculationrules+json" })
                        return;

                    // The body is UTF-8 decoded, whatever the charset of the Content-Type
                    var bodyBytes = (response.Body ?? []).AsSpan();
                    if (bodyBytes.StartsWith<byte>([0xEF, 0xBB, 0xBF]))
                    {
                        bodyBytes = bodyBytes[3..];
                    }

                    var bodyText = System.Text.Encoding.UTF8.GetString(bodyBytes);
                    SpeculationRuleSet ruleSet;
                    try
                    {
                        ruleSet = SpeculationRuleSet.Parse(bodyText, this, response.Url ?? url);
                    }
                    catch (Exception ex) when (ex is System.Text.Json.JsonException or TypeErrorException)
                    {
                        return;
                    }

                    AddSpeculationRuleSet(ruleSet);
                }, QueueGlobalTask);
            });
        }
    }
}

/// <summary>A hyperlink that the document rules may select. <see cref="Url"/> is null when it is not an HTTP(S) URL.</summary>
internal sealed class SpeculationLink(Element element, string href, string? rel, string? referrerPolicy, UrlRecord? url)
{
    public Element Element { get; } = element;

    public string Href { get; } = href;

    public string? Rel { get; } = rel;

    public string? ReferrerPolicy { get; } = referrerPolicy;

    public UrlRecord? Url { get; } = url;
}

/// <summary>The hyperlinks of a document in shadow-including tree order, and what their URLs were computed with.</summary>
internal sealed record SpeculationHyperlinks(int DomVersion, string BaseUrl, Encodings.WebEncodingId Encoding, List<SpeculationLink> Hyperlinks);

/// <summary>The candidates of the speculation rules of a document, and what they were computed with.</summary>
internal sealed class SpeculativeLoads
{
    private bool? _hasImmediateCandidates;

    public required int RuleSetsVersion { get; init; }

    public required bool CanPrerender { get; init; }

    public required int DomVersion { get; init; }

    public required int ElementStateVersion { get; init; }

    /// <summary>Whether the candidates depend on selectors: on the DOM and on the states of the elements.</summary>
    public required bool HasSelectors { get; init; }

    /// <summary>All the hyperlinks of the document, or null when no rule selects links.</summary>
    public required SpeculationHyperlinks? Hyperlinks { get; set; }

    /// <summary>The hyperlinks with an HTTP(S) URL that are being rendered.</summary>
    public required List<SpeculationLink> Links { get; init; }

    public required List<SpeculativeLoadCandidate> Candidates { get; init; }

    public bool HasImmediateCandidates => _hasImmediateCandidates ??= Candidates.Exists(static candidate => candidate.Eagerness == SpeculationEagerness.Immediate);

    /// <summary>
    /// The groups of redundant candidates (https://html.spec.whatwg.org/multipage/speculative-loading.html#sl-candidate-redundant-with):
    /// each group starts with a candidate, followed by the other candidates redundant with it that are at least as eager. The
    /// candidates of the same eagerness that are redundant with each other have the same group.
    /// </summary>
    public List<List<SpeculativeLoadCandidate>> Groups => field ??= CreateGroups(Candidates);

    private static List<List<SpeculativeLoadCandidate>> CreateGroups(List<SpeculativeLoadCandidate> candidates)
    {
        var redundantCandidates = new Dictionary<(bool IsPrerender, UrlSearchVariance NoVarySearchHint, string Url), List<SpeculativeLoadCandidate>>();
        var knownGroups = new HashSet<(List<SpeculativeLoadCandidate> RedundantCandidates, SpeculationEagerness Eagerness)>();
        var firstCandidates = new List<(SpeculativeLoadCandidate Candidate, List<SpeculativeLoadCandidate> RedundantCandidates)>();
        foreach (var candidate in candidates)
        {
            var key = (candidate.IsPrerender, candidate.NoVarySearchHint, candidate.NoVarySearchHint.GetEquivalenceKey(candidate.Url));
            if (!redundantCandidates.TryGetValue(key, out var list))
            {
                list = [];
                redundantCandidates.Add(key, list);
            }

            if (knownGroups.Add((list, candidate.Eagerness)))
            {
                firstCandidates.Add((candidate, list));
            }

            list.Add(candidate);
        }

        var groups = new List<List<SpeculativeLoadCandidate>>(firstCandidates.Count);
        foreach (var (candidate, list) in firstCandidates)
        {
            var group = new List<SpeculativeLoadCandidate> { candidate };
            foreach (var other in list)
            {
                if (!ReferenceEquals(other, candidate) && other.Eagerness <= candidate.Eagerness)
                {
                    group.Add(other);
                }
            }

            groups.Add(group);
        }

        return groups;
    }
}

/// <summary>What a prefetch record and a candidate have in common when the record is still being speculated (https://wicg.github.io/nav-speculation/prefetch.html#prefetch-record-still-being-speculated).</summary>
internal readonly record struct PrefetchRecordKey(bool IsPrerender, string Url, bool RequiresAnonymousClientIp, UrlSearchVariance NoVarySearchHint, string ReferrerPolicy);

/// <summary>https://html.spec.whatwg.org/multipage/speculative-loading.html#speculative-load-candidate (a prefetch candidate or a prerender candidate).</summary>
internal sealed class SpeculativeLoadCandidate(UrlRecord url, SpeculationRule rule, UrlSearchVariance noVarySearchHint, string referrerPolicy, bool isPrerender)
{
    public UrlRecord Url { get; } = url;

    public SpeculationRule Rule { get; } = rule;

    /// <summary>The hint of the rule: the candidates with equal hints share its instance.</summary>
    public UrlSearchVariance NoVarySearchHint { get; } = noVarySearchHint;

    public SpeculationEagerness Eagerness => Rule.Eagerness;

    public string ReferrerPolicy { get; } = referrerPolicy;

    public bool IsPrerender { get; } = isPrerender;

    public PrefetchRecordKey GetRecordKey() => new(IsPrerender, Url.Serialize(), Rule.RequiresAnonymousClientIp, NoVarySearchHint, ReferrerPolicy);
}
