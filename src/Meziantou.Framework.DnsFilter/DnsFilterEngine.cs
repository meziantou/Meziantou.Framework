using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace Meziantou.Framework.DnsFilter;

/// <summary>
/// A DNS filter matching engine that evaluates DNS queries against a set of filter rules.
/// Supports efficient exact domain matching, subdomain matching, wildcard, and regex patterns.
/// </summary>
/// <remarks>
/// <see cref="Evaluate"/> is safe to call concurrently, and <see cref="Reload"/> swaps the rule set
/// atomically. <see cref="DnsFilterRuleSet"/> itself is not thread-safe for concurrent mutation;
/// the engine takes a snapshot when it builds, so mutating a rule set afterwards never affects an
/// engine already built from it.
/// </remarks>
public sealed class DnsFilterEngine
{
    private volatile FilterData _data;

    /// <summary>
    /// Gets the <c>/regex/</c> rules of the current rule set that were disabled because their regular expression took too long
    /// to evaluate a name. A disabled rule matches nothing until the next call to <see cref="Reload"/>.
    /// </summary>
    /// <remarks>
    /// The list is a snapshot, in no particular order. This property is safe to read during calls to <see cref="Evaluate"/>.
    /// Read it before <see cref="Reload"/> to log the rules, or to report them to the author of the list.
    /// </remarks>
    public IReadOnlyList<DnsFilterRule> DisabledRules => _data.GetDisabledRules();

    /// <summary>
    /// Initializes a new instance of the <see cref="DnsFilterEngine"/> class with the specified rule set.
    /// </summary>
    /// <param name="ruleSet">The rule set to use for matching.</param>
    public DnsFilterEngine(DnsFilterRuleSet ruleSet)
    {
        ArgumentNullException.ThrowIfNull(ruleSet);
        _data = BuildFilterData(ruleSet);
    }

    /// <summary>
    /// Atomically replaces the current rule set with a new one. Thread-safe with respect to
    /// concurrent <see cref="Evaluate"/> calls.
    /// </summary>
    /// <param name="ruleSet">The new rule set.</param>
    public void Reload(DnsFilterRuleSet ruleSet)
    {
        ArgumentNullException.ThrowIfNull(ruleSet);
        _data = BuildFilterData(ruleSet);
    }

    /// <summary>
    /// Evaluates a DNS query against the filter rules.
    /// </summary>
    /// <param name="domain">The queried domain name, in presentation format (RFC 1035 section 5.1): a dot or a backslash
    /// inside a label is written <c>\.</c> or <c>\\</c>, and any octet can be written <c>\DDD</c>. The labels can hold any
    /// character. Internationalized names are converted to their punycode form before matching.</param>
    /// <param name="queryType">The DNS query type. Pass the raw QTYPE cast to
    /// <see cref="DnsFilterQueryType"/> even when it is not a named member.</param>
    /// <param name="client">Optional client information for <c>$client</c> and <c>$ctag</c> matching.
    /// When a dimension is not supplied, rules scoped on it do not match.</param>
    /// <returns>A <see cref="DnsFilterResult"/> indicating whether the query is blocked, allowed,
    /// rewritten, or unmatched. This method does not throw for malformed or hostile input.</returns>
    public DnsFilterResult Evaluate(string domain, DnsFilterQueryType queryType = DnsFilterQueryType.A, DnsClientInfo client = default)
    {
        ArgumentNullException.ThrowIfNull(domain);

        if (!DnsDomainName.TryNormalizeQueriedName(domain, out var name))
            return DnsFilterResult.NotMatched;

        // A socket bound to an IPv6 address reports the IPv4 clients in this form
        if (client.Address is { IsIPv4MappedToIPv6: true } address)
        {
            client = new DnsClientInfo { Address = address.MapToIPv4(), Name = client.Name, Tags = client.Tags };
        }

        var data = _data;
        var state = new MatchState { Data = data };

        // The exceptions that cancel rewrites must be known before the rewrites are considered
        if (data.RewriteExceptions is not null)
        {
            state.MatchingRewriteExceptions = [];
            state.IsReadingRewriteExceptions = true;
            Visit(data.RewriteExceptions, ref state, name, queryType, client);
            state.IsReadingRewriteExceptions = false;
        }

        Visit(data.Rules, ref state, name, queryType, client);

        if (state.Best is null)
            return DnsFilterResult.NotMatched;

        return state.Best.Action is DnsFilterAction.Allow
            ? DnsFilterResult.Allowed(state.Best)
            : DnsFilterResult.Blocked(state.Best);
    }

    /// <summary>Considers the rules of an index that can match the name.</summary>
    private static void Visit(RuleIndex index, ref MatchState state, string name, DnsFilterQueryType queryType, in DnsClientInfo client)
    {
        // 1. Exact domain match.
        if (index.ExactDomainRules.Count > 0 && index.ExactDomainRules.TryGetValue(name, out var exact))
        {
            ConsiderBucket(exact, ref state, name, queryType, client, requirePatternMatch: false);
        }

        // 2. Suffix (subdomain) match: the name itself and each of its parents. A dot always separates two labels in a
        //    normalized name.
        if (index.SuffixDomainRules.Count > 0 || index.SuffixPatternRules.Count > 0)
        {
            var suffixLookup = index.SuffixDomainRules.GetAlternateLookup<ReadOnlySpan<char>>();
            var patternLookup = index.SuffixPatternRules.GetAlternateLookup<ReadOnlySpan<char>>();

            var current = name.AsSpan();
            while (true)
            {
                if (suffixLookup.TryGetValue(current, out var suffixRules))
                {
                    ConsiderBucket(suffixRules, ref state, name, queryType, client, requirePatternMatch: false);
                }

                if (patternLookup.TryGetValue(current, out var patternRules))
                {
                    ConsiderBucket(patternRules, ref state, name, queryType, client, requirePatternMatch: true);
                }

                var dotIndex = current.IndexOf('.');
                if (dotIndex < 0)
                    break;

                current = current[(dotIndex + 1)..];
            }
        }

        // 3. Pattern rules with no indexable suffix.
        foreach (var rule in index.PatternRules)
        {
            Consider(rule, ref state, name, queryType, client, requirePatternMatch: true);
        }
    }

    private static void ConsiderBucket(object bucket, ref MatchState state, string name, DnsFilterQueryType queryType, in DnsClientInfo client, bool requirePatternMatch)
    {
        if (bucket is DnsFilterRule single)
        {
            Consider(single, ref state, name, queryType, client, requirePatternMatch);
            return;
        }

        foreach (var rule in (List<DnsFilterRule>)bucket)
        {
            Consider(rule, ref state, name, queryType, client, requirePatternMatch);
        }
    }

    private static void Consider(DnsFilterRule rule, ref MatchState state, string name, DnsFilterQueryType queryType, in DnsClientInfo client, bool requirePatternMatch)
    {
        if (state.IsReadingRewriteExceptions)
        {
            if (Matches(rule, state.Data, name, queryType, client, requirePatternMatch))
            {
                state.MatchingRewriteExceptions!.Add(rule);
            }

            return;
        }

        // Cheap ordering checks first: a rule that cannot beat the incumbent needs no matching work.
        var rank = GetRank(rule);
        if (rank < state.Rank)
            return;

        var specificity = GetSpecificity(rule);
        if (rank == state.Rank && specificity <= state.Specificity)
            return;

        if (state.MatchingRewriteExceptions is not null && IsRewriteCanceled(rule, state.MatchingRewriteExceptions))
            return;

        if (!Matches(rule, state.Data, name, queryType, client, requirePatternMatch))
            return;

        state.Best = rule;
        state.Rank = rank;
        state.Specificity = specificity;
    }

    /// <summary>Returns whether a rule applies to a query. Its domain, if any, is already known to match.</summary>
    private static bool Matches(DnsFilterRule rule, FilterData data, string name, DnsFilterQueryType queryType, in DnsClientInfo client, bool requirePatternMatch)
    {
        // Almost all the rules only have a domain
        if (rule.Options is not { } options)
            return true;

        return MatchesDnsType(options, queryType) &&
            !IsExcludedByDenyAllow(options, name) &&
            MatchesClient(options, client) &&
            MatchesCtag(options, client) &&
            (!requirePatternMatch || MatchesPattern(rule, options, data, name));
    }

    /// <summary>
    /// Returns whether an exception with <c>$dnsrewrite</c> cancels the rewrite of the rule. As for the other exceptions,
    /// only an <c>$important</c> one applies to an <c>$important</c> rule.
    /// </summary>
    private static bool IsRewriteCanceled(DnsFilterRule rule, List<DnsFilterRule> exceptions)
    {
        if (rule.Rewrite is not { } rewrite)
            return false;

        foreach (var exception in exceptions)
        {
            if ((exception.IsImportant || !rule.IsImportant) && (exception.Rewrite is null || exception.Rewrite.IsSameRewrite(rewrite)))
                return true;
        }

        return false;
    }

    private struct MatchState
    {
        public required FilterData Data;
        public DnsFilterRule? Best;
        public int Rank;
        public int Specificity;
        public bool IsReadingRewriteExceptions;
        public List<DnsFilterRule>? MatchingRewriteExceptions;
    }

    /// <summary>
    /// Priority of a rule, highest wins. An <c>$important</c> exception outranks an
    /// <c>$important</c> block, which is what makes <c>@@…$important</c> usable as an override
    /// against a blocklist the operator does not control.
    /// </summary>
    private static int GetRank(DnsFilterRule rule) => (rule.IsImportant, rule.Action) switch
    {
        (true, DnsFilterAction.Allow) => 4,
        (true, _) => 3,
        (false, DnsFilterAction.Allow) => 2,
        _ => 1,
    };

    /// <summary>
    /// Tie-break within a priority level: a rewrite beats a plain block, then the more specific
    /// rule wins. Without this the winner would be whichever rule the index happened to yield first.
    /// </summary>
    private static int GetSpecificity(DnsFilterRule rule)
    {
        var score = rule.ExactDomain is not null ? 1_000_000
            : rule.DomainSuffix is not null ? 1_000 + rule.DomainSuffix.Length
            : 1;

        if (rule.Rewrite is not null)
        {
            score += 10_000_000;
        }

        return score;
    }

    private static bool MatchesPattern(DnsFilterRule rule, DnsFilterRuleOptions options, FilterData data, string domain)
    {
        if (options.Wildcard is not null)
            return options.Wildcard.IsMatch(domain);

        if (options.RequiredLiteral is not null && !domain.Contains(options.RequiredLiteral, StringComparison.Ordinal))
            return false;

        if (data.IsDisabled(rule))
            return false;

        // The timeout is a wall-clock one: the first failure can come from a thread that was descheduled
        const int MaxAttempts = 2;
        for (var i = 0; i < MaxAttempts; i++)
        {
            try
            {
                return options.Pattern!.IsMatch(domain);
            }
            catch (RegexMatchTimeoutException)
            {
            }
        }

        // A client that repeats the name must not stall the resolver each time
        data.Disable(rule);
        return false;
    }

    private static bool MatchesDnsType(DnsFilterRuleOptions rule, DnsFilterQueryType queryType)
    {
        if (rule.AllowedDnsTypes is not null && !rule.AllowedDnsTypes.Contains(queryType))
            return false;

        if (rule.ExcludedDnsTypes is not null && rule.ExcludedDnsTypes.Contains(queryType))
            return false;

        return true;
    }

    private static bool IsExcludedByDenyAllow(DnsFilterRuleOptions rule, string domain)
    {
        if (rule.DenyAllowDomains is null)
            return false;

        foreach (var allowed in rule.DenyAllowDomains)
        {
            if (domain.Equals(allowed, StringComparison.Ordinal) ||
                (domain.Length > allowed.Length &&
                 domain[domain.Length - allowed.Length - 1] is '.' &&
                 domain.EndsWith(allowed, StringComparison.Ordinal)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool MatchesClient(DnsFilterRuleOptions rule, DnsClientInfo client)
    {
        if (rule.ClientSpecs is null)
            return true;

        var hasInclusions = false;
        var matchedInclusion = false;

        foreach (var spec in rule.ClientSpecs)
        {
            if (spec.IsExclusion)
            {
                // The caller may not have supplied the dimension this spec is written against. An
                // exclusion that cannot be evaluated must not be assumed satisfied, or a
                // "block for everyone except X" rule would end up applying to X itself.
                if (!CanEvaluate(spec, client) || MatchesClientSpec(spec, client))
                    return false;
            }
            else
            {
                hasInclusions = true;
                if (CanEvaluate(spec, client) && MatchesClientSpec(spec, client))
                {
                    matchedInclusion = true;
                }
            }
        }

        return !hasInclusions || matchedInclusion;
    }

    private static bool CanEvaluate(DnsFilterClientSpec spec, DnsClientInfo client)
    {
        if (spec.Address is not null || spec.Network is not null)
            return client.Address is not null;

        return client.Name is not null;
    }

    private static bool MatchesClientSpec(DnsFilterClientSpec spec, DnsClientInfo client)
    {
        if (spec.Address is not null)
            return spec.Address.Equals(client.Address);

        if (spec.Network is not null)
            return spec.Network.Value.Contains(client.Address!);

        return spec.Name is not null && spec.Name.Equals(client.Name, StringComparison.OrdinalIgnoreCase);
    }

    private static bool MatchesCtag(DnsFilterRuleOptions rule, DnsClientInfo client)
    {
        if (rule.TagSpec is null)
            return true;

        if (client.Tags is null || client.Tags.Count is 0)
            return false;

        // Exclusions and inclusions are both requirements, not alternatives.
        if (rule.TagSpec.ExcludedTags is not null)
        {
            foreach (var tag in rule.TagSpec.ExcludedTags)
            {
                if (ContainsTag(client.Tags, tag))
                    return false;
            }
        }

        if (rule.TagSpec.IncludedTags is not null)
        {
            foreach (var tag in rule.TagSpec.IncludedTags)
            {
                if (ContainsTag(client.Tags, tag))
                    return true;
            }

            return false;
        }

        return true;
    }

    private static bool ContainsTag(IReadOnlyList<string> tags, string tag)
    {
        foreach (var candidate in tags)
        {
            if (candidate.Equals(tag, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static FilterData BuildFilterData(DnsFilterRuleSet ruleSet)
    {
        var rules = ruleSet.ToArray();

        // Pass 1: collect the identities disabled by $badfilter, so disabled rules are never
        // indexed at all and the query path does not have to check for them.
        HashSet<string>? badFilterKeys = null;
        foreach (var rule in rules)
        {
            if (rule.IsBadFilter)
            {
                badFilterKeys ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                badFilterKeys.Add(rule.BadFilterKey);
            }
        }

        // Most rules derive their key from their pattern: looking it up as a span does not allocate it
        var disabledKeys = badFilterKeys?.GetAlternateLookup<ReadOnlySpan<char>>();

        var index = new RuleIndex(rules.Length);
        RuleIndex? rewriteExceptions = null;

        foreach (var rule in rules)
        {
            if (rule.IsBadFilter)
                continue;

            if (disabledKeys is { } keys && rule.IsBadFilterKeyIn(keys))
                continue;

            if (rule.IsRewriteException)
            {
                rewriteExceptions ??= new RuleIndex(capacity: 0);
                rewriteExceptions.Add(rule);
            }
            else
            {
                index.Add(rule);
            }
        }

        index.ExactDomainRules.TrimExcess();
        index.SuffixDomainRules.TrimExcess();
        return new FilterData(index, rewriteExceptions);
    }

    private sealed class FilterData(RuleIndex rules, RuleIndex? rewriteExceptions)
    {
        private volatile ConcurrentDictionary<DnsFilterRule, bool>? _disabledRules;

        public RuleIndex Rules { get; } = rules;

        /// <summary>Gets the exceptions with <c>$dnsrewrite</c>, or <see langword="null"/> when there is none.</summary>
        public RuleIndex? RewriteExceptions { get; } = rewriteExceptions;

        public bool IsDisabled(DnsFilterRule rule) => _disabledRules is { } disabledRules && disabledRules.ContainsKey(rule);

        public void Disable(DnsFilterRule rule)
        {
            if (_disabledRules is null)
            {
                Interlocked.CompareExchange(ref _disabledRules, new ConcurrentDictionary<DnsFilterRule, bool>(), comparand: null);
            }

            _disabledRules.TryAdd(rule, value: true);
        }

        public IReadOnlyList<DnsFilterRule> GetDisabledRules() => _disabledRules is { } disabledRules ? [.. disabledRules.Keys] : [];
    }

    private sealed class RuleIndex(int capacity)
    {
        public Dictionary<string, object> ExactDomainRules { get; } = new(capacity, StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, object> SuffixDomainRules { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, object> SuffixPatternRules { get; } = new(StringComparer.OrdinalIgnoreCase);

        public List<DnsFilterRule> PatternRules { get; } = [];

        public void Add(DnsFilterRule rule)
        {
            if (rule.ExactDomain is not null)
            {
                AddToIndex(ExactDomainRules, rule.ExactDomain, rule);
            }
            else if (rule.DomainSuffix is not null)
            {
                AddToIndex(SuffixDomainRules, rule.DomainSuffix, rule);
            }
            else if (rule.Options?.PatternSuffix is { } suffix)
            {
                // A wildcard rule anchored on a concrete multi-label suffix can be reached through
                // the parent-domain walk instead of being tested against every single query.
                AddToIndex(SuffixPatternRules, suffix, rule);
            }
            else
            {
                PatternRules.Add(rule);
            }
        }

        /// <summary>
        /// Stores the rule directly for the ~76% of keys that hold exactly one, promoting to a list
        /// only on the second insert.
        /// </summary>
        private static void AddToIndex(Dictionary<string, object> index, string key, DnsFilterRule rule)
        {
            if (!index.TryGetValue(key, out var existing))
            {
                index[key] = rule;
                return;
            }

            if (existing is List<DnsFilterRule> list)
            {
                list.Add(rule);
                return;
            }

            index[key] = new List<DnsFilterRule> { (DnsFilterRule)existing, rule };
        }
    }
}
