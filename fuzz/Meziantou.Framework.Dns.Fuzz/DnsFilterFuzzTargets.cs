using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Meziantou.Framework.DnsFilter;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.DnsFuzz;

/// <summary>
/// Targets of Meziantou.Framework.DnsFilter, which parses filter lists downloaded from third parties and matches the
/// queried names against them: parsing never throws and reports each line it skips, and the engine never throws and
/// returns the rule a naive evaluation of every rule would pick.
/// </summary>
public static partial class DnsFilterFuzzTargets
{
    private const int MaxQueries = 16;
    private const int MaxReferenceRules = 64;

    private static readonly IPAddress?[] ClientAddresses = [null, IPAddress.Parse("192.168.1.1"), IPAddress.Parse("192.168.1.5"), IPAddress.Parse("10.0.0.1"), IPAddress.IPv6Loopback, IPAddress.Parse("2001:db8::1")];
    private static readonly string?[] ClientNames = [null, "MyLaptop", "KidsTablet", "Desktop"];
    private static readonly string[]?[] ClientTags = [null, [], ["device_pc"], ["user_child", "device_phone"]];

    /// <summary>
    /// The first byte selects the format (<see cref="DnsFilterListFormat"/>), the rest is the list. Parsing never throws; the
    /// string, reader and diagnostics overloads agree; an auto-detected list parses the same as with the detected format;
    /// each diagnostic points to a line of the list, in order. The rules match one thing (an exact domain, a suffix or a
    /// pattern) with normalized names, and a rule without client scoping matches the domain it names on its own.
    /// </summary>
    [FuzzTarget("dns-filter-list")]
    [FuzzSeedSource(nameof(DnsSeeds.GetFilterListSeeds), MemberType = typeof(DnsSeeds))]
    [FuzzDictionary(nameof(DnsSeeds.FilterTokens), MemberType = typeof(DnsSeeds))]
    public static void List(byte formatByte, string text)
    {
        var format = (DnsFilterListFormat)(formatByte % 4);

        var result = DnsFilterListReader.ParseWithDiagnostics(text, format);
        var lines = ReadLines(text);
        if (format is DnsFilterListFormat.AutoDetect)
        {
            FuzzAssert.True(result.Format is DnsFilterListFormat.Hosts or DnsFilterListFormat.DomainsOnly or DnsFilterListFormat.AdBlock, $"Unexpected detected format {result.Format}");
            FuzzAssert.Equal(Describe(result), Describe(DnsFilterListReader.ParseWithDiagnostics(text, result.Format)), "An auto-detected list must parse as with the detected format");
        }
        else
        {
            FuzzAssert.Equal(format, result.Format, "The result must report the requested format");
        }

        using (var reader = new StringReader(text))
        {
            FuzzAssert.Equal(Describe(result), Describe(DnsFilterListReader.ParseWithDiagnostics(reader, format)), "The string and TextReader overloads must agree");
        }

        FuzzAssert.Equal(result.Rules.Count, DnsFilterListReader.Parse(text, format).Count, "Parse and ParseWithDiagnostics must agree");

        var previousLine = 0;
        foreach (var diagnostic in result.Diagnostics)
        {
            FuzzAssert.True(diagnostic.LineNumber >= 1 && diagnostic.LineNumber <= lines.Count, $"Diagnostic line {diagnostic.LineNumber} is out of the list ({lines.Count} lines)");
            FuzzAssert.True(diagnostic.LineNumber >= previousLine, "The diagnostics must be in the order of the lines");
            FuzzAssert.Equal(lines[diagnostic.LineNumber - 1], diagnostic.Line, "A diagnostic must give the text of its line");
            FuzzAssert.True(Enum.IsDefined(diagnostic.Error), $"Unexpected error {diagnostic.Error}");
            _ = diagnostic.ToString();
            previousLine = diagnostic.LineNumber;
        }

        var checkedRules = 0;
        foreach (var rule in result.Rules)
        {
            CheckRule(rule, result.Format);
            if (checkedRules < MaxReferenceRules && CheckRuleMatchesItsDomain(rule))
            {
                checkedRules++;
            }
        }
    }

    /// <summary>
    /// The first byte selects the format, then come the list and the queries, separated by NUL characters. A query is
    /// two bytes for the query type, a byte that selects the client (address, name, tags), then the name. The engine never
    /// throws, is deterministic, and its result is consistent with the rule it returns. The rule wins over every other
    /// matching rule: it has the highest priority (<c>$important</c>, then exceptions) and specificity of the rules that
    /// match on their own, whatever the order of the list. An exception with <c>$dnsrewrite</c> never allows a name: it only
    /// cancels rewrites. The shortcuts of the pattern rules (the literal a name must contain, the domain suffix the rule is
    /// indexed by, the search of the wildcards) agree with the regular expression.
    /// </summary>
    [FuzzTarget("dns-filter-engine")]
    [FuzzSeedSource(nameof(DnsSeeds.GetFilterEngineSeeds), MemberType = typeof(DnsSeeds))]
    [FuzzDictionary(nameof(DnsSeeds.FilterTokens), MemberType = typeof(DnsSeeds))]
    public static void Engine(ReadOnlySpan<byte> data)
    {
        var format = (DnsFilterListFormat)(FuzzReader.ReadByte(ref data) % 4);
        var text = FuzzText.Decode(FuzzReader.ReadUntil(ref data, 0));

        var rules = DnsFilterListReader.Parse(text, format).ToArray();

        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddRange(rules);
        var engine = new DnsFilterEngine(ruleSet);

        var reversedRuleSet = new DnsFilterRuleSet();
        reversedRuleSet.AddRange(rules.Reverse());
        var reversedEngine = new DnsFilterEngine(reversedRuleSet);

        var queries = new List<(string Domain, DnsFilterQueryType QueryType, DnsClientInfo Client, DnsFilterResult Result)>();

        // A naive evaluation: each rule on its own, minus the rules a $badfilter rule disables
        DnsFilterEngine[]? singleRuleEngines = null;
        DnsFilterRule[]? activeRules = null;
        if (rules.Length <= MaxReferenceRules)
        {
            var disabledKeys = rules.Where(rule => rule.IsBadFilter).Select(rule => rule.BadFilterKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
            activeRules = [.. rules.Where(rule => !rule.IsBadFilter && !disabledKeys.Contains(rule.BadFilterKey))];

            // The exceptions that cancel rewrites match nothing on their own, but change the result of the other rules
            var rewriteExceptions = activeRules.Where(rule => rule.IsRewriteException).ToArray();
            activeRules = [.. activeRules.Where(rule => !rule.IsRewriteException)];
            singleRuleEngines = [.. activeRules.Select(rule =>
            {
                var single = new DnsFilterRuleSet();
                single.Add(rule);
                single.AddRange(rewriteExceptions);
                return new DnsFilterEngine(single);
            })];
        }

        for (var i = 0; i < MaxQueries && !data.IsEmpty; i++)
        {
            var queryType = (DnsFilterQueryType)((FuzzReader.ReadByte(ref data) << 8) | FuzzReader.ReadByte(ref data));
            var clientSelector = FuzzReader.ReadByte(ref data);
            var client = new DnsClientInfo
            {
                Address = FuzzReader.Pick(ClientAddresses, clientSelector),
                Name = FuzzReader.Pick(ClientNames, (byte)(clientSelector >> 3)),
                Tags = FuzzReader.Pick(ClientTags, (byte)(clientSelector >> 5)),
            };

            var domain = FuzzText.Decode(FuzzReader.ReadUntil(ref data, 0));
            var result = engine.Evaluate(domain, queryType, client);
            var again = engine.Evaluate(domain, queryType, client);
            var reversed = reversedEngine.Evaluate(domain, queryType, client);

            // A regular expression that exceeds the time limit is disabled, and the results are not comparable anymore
            if (engine.DisabledRules.Count > 0 || reversedEngine.DisabledRules.Count > 0)
                return;

            CheckResult(result, rules);
            queries.Add((domain, queryType, client, result));
            FuzzAssert.True(ReferenceEquals(result.MatchingRule, again.MatchingRule) && result.Action == again.Action, "Evaluate must be deterministic");

            FuzzAssert.Equal(GetPriority(result), GetPriority(reversed), "The result must not depend on the order of the rules");

            if (singleRuleEngines is not null && activeRules is not null)
            {
                var expected = (Rank: 0, Specificity: 0, Action: DnsFilterAction.None);
                for (var j = 0; j < singleRuleEngines.Length; j++)
                {
                    var single = singleRuleEngines[j].Evaluate(domain, queryType, client);
                    if (singleRuleEngines[j].DisabledRules.Count > 0)
                        return;

                    if (single.IsMatched)
                    {
                        FuzzAssert.True(ReferenceEquals(single.MatchingRule, activeRules[j]), "A single-rule engine can only return its rule");
                        var priority = GetPriority(single);
                        if (priority.Rank > expected.Rank || (priority.Rank == expected.Rank && priority.Specificity > expected.Specificity))
                        {
                            expected = priority;
                        }
                    }
                }

                FuzzAssert.Equal(expected, GetPriority(result), $"The engine must pick the best of the rules that match {FuzzAssert.Format(domain)} on their own");
            }

            CheckPatternShortcuts(rules, domain);
            CheckCreatedRules(domain, queryType);
        }

        CheckReload(engine, ruleSet, rules, queries);
    }

    /// <summary>
    /// The first byte selects the escape sequences of the labels, then come the labels to add in front of the name and the name,
    /// separated by NUL characters. A name that a suffix rule blocks stays blocked with any labels in front of it, whatever their
    /// octets, as long as the result can be a name: this is what a tracker does to bypass the filter. The same goes for a wildcard
    /// rule and for a regular expression, and the exception of a <c>$denyallow</c> applies too.
    /// </summary>
    [FuzzTarget("dns-filter-subdomain")]
    [FuzzSeedSource(nameof(GetSubdomainSeeds))]
    [FuzzDictionary(nameof(DnsSeeds.FilterTokens), MemberType = typeof(DnsSeeds))]
    public static void Subdomain(ReadOnlySpan<byte> data)
    {
        var escapeMode = FuzzReader.ReadByte(ref data) % 3;
        var labels = FuzzReader.ReadUntil(ref data, 0);
        var domain = FuzzText.Decode(FuzzReader.ReadUntil(ref data, 0));
        if (!DnsDomainName.TryNormalize(domain, out var normalized))
            return;

        // The octets of the labels: a dot separates two of them only when it is not escaped
        var prefix = new StringBuilder();
        var octetCount = 0;
        var labelLength = 0;
        foreach (var octet in labels)
        {
            if (octet is (byte)'.')
            {
                if (labelLength is 0)
                    return;

                prefix.Append('.');
                labelLength = 0;
            }
            else
            {
                // The octet 1 stands for a dot inside a label
                var value = octet is 1 ? (byte)'.' : octet;
                if (value is (byte)'.' or (byte)'\\' && escapeMode is not 1)
                {
                    prefix.Append('\\').Append((char)value);
                }
                else if (escapeMode is 1 || value is < 0x21 or > 0x7E)
                {
                    prefix.Append('\\').Append(value.ToString("D3", CultureInfo.InvariantCulture));
                }
                else
                {
                    prefix.Append((char)value);
                }

                labelLength++;
            }

            octetCount++;
            if (labelLength > 63)
                return;
        }

        if (labelLength is 0 || octetCount + 1 + normalized.Length > 253)
            return;

        var name = prefix.Append('.').Append(normalized).ToString();
        foreach (var rule in new[] { $"||{normalized}^", $"||*{normalized}^", $"/{Regex.Escape(normalized)}$/", $"||{normalized}^$dnstype=A" })
        {
            var ruleSet = new DnsFilterRuleSet();
            FuzzAssert.Equal(0, ruleSet.AddFromList(rule, DnsFilterListFormat.AdBlock).Count, $"The rule {FuzzAssert.Format(rule)} must be valid");
            var engine = new DnsFilterEngine(ruleSet);
            FuzzAssert.Equal(DnsFilterAction.Block, engine.Evaluate(normalized).Action, $"The rule {FuzzAssert.Format(rule)} must block its domain");
            FuzzAssert.Equal(DnsFilterAction.Block, engine.Evaluate(name).Action, $"The rule {FuzzAssert.Format(rule)} must block the subdomain {FuzzAssert.Format(name)}");
        }

        var exceptions = new DnsFilterRuleSet();
        exceptions.AddFromList($"/^/$denyallow={normalized}", DnsFilterListFormat.AdBlock);
        FuzzAssert.Equal(1, exceptions.Count, "The rule must be valid");
        FuzzAssert.False(new DnsFilterEngine(exceptions).Evaluate(name).IsMatched, $"$denyallow must apply to the subdomain {FuzzAssert.Format(name)}");
    }

    /// <summary>
    /// A regular expression, a NUL character, then a name. Whatever the expression, which comes from a third party, one evaluation
    /// takes a bounded time, and a rule that exceeds the limit is reported, does not match, and is not evaluated again. A line
    /// break in the expression starts another rule, which can match the name when the first one is disabled.
    /// </summary>
    [FuzzTarget("dns-filter-regex")]
    [FuzzSeedSource(nameof(GetRegexSeeds))]
    [FuzzDictionary(nameof(DnsSeeds.FilterTokens), MemberType = typeof(DnsSeeds))]
    public static void RegularExpression(ReadOnlySpan<byte> data)
    {
        var pattern = FuzzText.Decode(FuzzReader.ReadUntil(ref data, 0));
        var name = FuzzText.Decode(data);
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("/" + pattern + "/", DnsFilterListFormat.AdBlock);
        var engine = new DnsFilterEngine(ruleSet);

        // The limit is 20 ms, twice. Leave time for the instrumentation and for a busy machine
        var evaluationLimit = TimeSpan.FromSeconds(2) * Math.Max(1, ruleSet.Count);
        var stopwatch = Stopwatch.StartNew();
        var result = engine.Evaluate(name);
        var elapsed = stopwatch.Elapsed;
        FuzzAssert.True(elapsed < evaluationLimit, $"Evaluating {FuzzAssert.Format(name)} with {FuzzAssert.Format(pattern)} took {elapsed}");

        var disabledRules = engine.DisabledRules;
        if (disabledRules.Count is 0)
            return;

        FuzzAssert.False(result.MatchingRule is not null && disabledRules.Contains(result.MatchingRule), "A rule that exceeds the limit must not match");
        FuzzAssert.True(disabledRules.All(ruleSet.Rules.Contains), "Only the rules of the engine can be disabled");
        stopwatch.Restart();
        for (var i = 0; i < 100; i++)
        {
            var again = engine.Evaluate(name);
            FuzzAssert.False(again.MatchingRule is not null && disabledRules.Contains(again.MatchingRule), "A disabled rule must not match");
        }

        FuzzAssert.True(stopwatch.Elapsed < evaluationLimit * 2, $"A disabled rule must not be evaluated again: {FuzzAssert.Format(pattern)}");
    }

    public static IEnumerable<(string Name, byte[] Data)> GetSubdomainSeeds()
    {
        string[] labels = ["x", "x=1", "a b", "x/y", "x*", "a\u0001b", "\u0001", "\\", "a\\\u0001", "\n", "x.y=.z", "\u007F", "é"];
        for (var i = 0; i < labels.Length; i++)
        {
            yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"subdomain-{i}"), [(byte)i], labels[i] + "\0ads.example.com");
        }
    }

    public static IEnumerable<(string Name, byte[] Data)> GetRegexSeeds()
    {
        (string Pattern, string Name)[] seeds =
        [
            ("^(?=a)(a+)+$", new string('a', 60) + ".example.com"),
            ("^(a+)+$", new string('a', 60) + ".example.com"),
            ("^(.*[ab].{0,60}){30}x$", string.Join('.', Enumerable.Repeat(string.Concat(Enumerable.Repeat("ab", 30)), 4))),
            ("(.{0,20}a){20}x", string.Join('.', Enumerable.Repeat(new string('a', 60), 4))),
            (@"^track[0-9]+\.example\.org$", "track42.example.org"),
            (@"^(.+)\.\1$", "ads.example.ads.example"),
            ("[a-z0-9]{32,}", new string('a', 40) + ".example.com"),
        ];

        for (var i = 0; i < seeds.Length; i++)
        {
            yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"regex-{i}"), [], seeds[i].Pattern + "\0" + seeds[i].Name);
        }
    }

    private static void CheckReload(DnsFilterEngine engine, DnsFilterRuleSet ruleSet, DnsFilterRule[] rules, List<(string Domain, DnsFilterQueryType QueryType, DnsClientInfo Client, DnsFilterResult Result)> queries)
    {
        var otherRuleSet = new DnsFilterRuleSet();
        otherRuleSet.AddRange(rules.Where((_, index) => index % 2 is 0));
        var otherEngine = new DnsFilterEngine(otherRuleSet);

        engine.Reload(otherRuleSet);
        foreach (var (domain, queryType, client, _) in queries)
        {
            FuzzAssert.True(IsSameResult(otherEngine.Evaluate(domain, queryType, client), engine.Evaluate(domain, queryType, client)), $"A reloaded engine must evaluate {FuzzAssert.Format(domain)} as an engine built from the new rule set");
        }

        engine.Reload(ruleSet);
        foreach (var (domain, queryType, client, result) in queries)
        {
            FuzzAssert.True(IsSameResult(result, engine.Evaluate(domain, queryType, client)), $"Reloading the first rule set must give the first result for {FuzzAssert.Format(domain)}");
        }
    }

    private static bool IsSameResult(DnsFilterResult expected, DnsFilterResult actual)
    {
        return expected.Action == actual.Action && ReferenceEquals(expected.MatchingRule, actual.MatchingRule) && ReferenceEquals(expected.Rewrite, actual.Rewrite);
    }

    /// <summary>
    /// <see cref="DnsFilterRule.CreateBlock"/> and <see cref="DnsFilterRule.CreateAllow"/> throw <see cref="ArgumentException"/>
    /// exactly for a name that is not a valid domain; otherwise the rule matches the name whatever its case, its subdomains
    /// only when asked, and neither its parent nor an unrelated name.
    /// </summary>
    private static void CheckCreatedRules(string domain, DnsFilterQueryType queryType)
    {
        var isValid = DnsDomainName.TryNormalize(domain, out var normalized);
        foreach (var action in (ReadOnlySpan<DnsFilterAction>)[DnsFilterAction.Block, DnsFilterAction.Allow])
        {
            foreach (var includeSubdomains in (ReadOnlySpan<bool>)[false, true])
            {
                DnsFilterRule rule;
                try
                {
                    rule = action is DnsFilterAction.Block ? DnsFilterRule.CreateBlock(domain, includeSubdomains) : DnsFilterRule.CreateAllow(domain, includeSubdomains);
                }
                catch (ArgumentException)
                {
                    FuzzAssert.False(isValid, $"{FuzzAssert.Format(domain)} is a valid domain, the rule must be created");
                    continue;
                }

                FuzzAssert.True(isValid, $"{FuzzAssert.Format(domain)} is not a valid domain, creating a rule must throw");
                FuzzAssert.Equal(action, rule.Action, "The rule must have the requested action");
                CheckRule(rule, DnsFilterListFormat.AdBlock);

                var ruleSet = new DnsFilterRuleSet();
                ruleSet.Add(rule);
                var engine = new DnsFilterEngine(ruleSet);
                var expectedAction = action is DnsFilterAction.Block ? DnsFilterAction.Block : DnsFilterAction.Allow;
                CheckCreatedRuleMatch(engine, rule, domain, queryType, expectedAction);
                CheckCreatedRuleMatch(engine, rule, normalized!.ToUpperInvariant(), queryType, expectedAction);

                var subdomain = "a." + normalized;
                if (DnsDomainName.TryNormalize(subdomain, out _))
                {
                    CheckCreatedRuleMatch(engine, rule, subdomain, queryType, includeSubdomains ? expectedAction : DnsFilterAction.None);
                }

                var dotIndex = normalized.IndexOf('.', StringComparison.Ordinal);
                if (dotIndex >= 0 && DnsDomainName.TryNormalize(normalized[(dotIndex + 1)..], out var parent))
                {
                    CheckCreatedRuleMatch(engine, rule, parent, queryType, DnsFilterAction.None);
                }

                const string Unrelated = "unrelated.invalid";
                if (normalized != Unrelated && !Unrelated.EndsWith("." + normalized, StringComparison.Ordinal))
                {
                    CheckCreatedRuleMatch(engine, rule, Unrelated, queryType, DnsFilterAction.None);
                }
            }
        }
    }

    private static void CheckCreatedRuleMatch(DnsFilterEngine engine, DnsFilterRule rule, string domain, DnsFilterQueryType queryType, DnsFilterAction expectedAction)
    {
        var result = engine.Evaluate(domain, queryType);
        FuzzAssert.Equal(expectedAction, result.Action, $"The rule {FuzzAssert.Format(rule.OriginalText)} must give {expectedAction} for {FuzzAssert.Format(domain)}");
        FuzzAssert.True(ReferenceEquals(expectedAction is DnsFilterAction.None ? null : rule, result.MatchingRule), $"The rule {FuzzAssert.Format(rule.OriginalText)} must be the matching rule of {FuzzAssert.Format(domain)}");
    }

    private static void CheckResult(DnsFilterResult result, DnsFilterRule[] rules)
    {
        FuzzAssert.Equal(result.MatchingRule is not null, result.IsMatched, "IsMatched must be true exactly when there is a matching rule");
        FuzzAssert.Equal(result.Action is DnsFilterAction.Rewrite, result.Rewrite is not null, "Rewrite must be set exactly for the Rewrite action");
        if (result.MatchingRule is not { } rule)
        {
            FuzzAssert.Equal(DnsFilterAction.None, result.Action, "A query that matches no rule has no action");
            return;
        }

        FuzzAssert.True(rules.Contains(rule), "The matching rule must be one of the rules of the engine");
        FuzzAssert.False(rule.IsBadFilter, "A $badfilter rule never matches");
        FuzzAssert.False(rule.IsRewriteException, "An exception with $dnsrewrite only cancels rewrites");
        var expectedAction = rule.Action is DnsFilterAction.Allow ? DnsFilterAction.Allow : rule.Rewrite is null ? DnsFilterAction.Block : DnsFilterAction.Rewrite;
        FuzzAssert.Equal(expectedAction, result.Action, "The action must be the action of the matching rule");
        FuzzAssert.True(ReferenceEquals(rule.Rewrite, result.Rewrite), "The rewrite must be the rewrite of the matching rule");
    }

    /// <summary>The ordering of <c>DnsFilterEngine</c>: the priority of the rule, then its specificity.</summary>
    private static (int Rank, int Specificity, DnsFilterAction Action) GetPriority(DnsFilterResult result)
    {
        if (result.MatchingRule is not { } rule)
            return (0, 0, DnsFilterAction.None);

        var rank = (rule.IsImportant, rule.Action) switch
        {
            (true, DnsFilterAction.Allow) => 4,
            (true, _) => 3,
            (false, DnsFilterAction.Allow) => 2,
            _ => 1,
        };

        var specificity = rule.ExactDomain is not null ? 1_000_000 : rule.DomainSuffix is not null ? 1_000 + rule.DomainSuffix.Length : 1;
        if (rule.Rewrite is not null)
        {
            specificity += 10_000_000;
        }

        return (rank, specificity, result.Action);
    }

    private static void CheckPatternShortcuts(DnsFilterRule[] rules, string domain)
    {
        if (!DnsDomainName.TryNormalizeQueriedName(domain, out var name))
            return;

        foreach (var rule in rules)
        {
            if (rule.PatternText is not { } patternText)
                continue;

            bool isMatch;
            try
            {
                isMatch = Regex.IsMatch(name, patternText, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(20));
            }
            catch (RegexMatchTimeoutException)
            {
                continue;
            }

            if (rule.Options!.Wildcard is { } wildcard)
            {
                FuzzAssert.Equal(isMatch, wildcard.IsMatch(name), $"The wildcards of {FuzzAssert.Format(rule.OriginalText)} must match {FuzzAssert.Format(name)} as the regular expression {FuzzAssert.Format(patternText)}");
            }

            if (!isMatch)
                continue;

            if (rule.Options.RequiredLiteral is { } literal)
            {
                FuzzAssert.True(name.Contains(literal, StringComparison.Ordinal), $"The pattern {FuzzAssert.Format(rule.PatternText)} matches {FuzzAssert.Format(name)}, which does not contain its required literal {FuzzAssert.Format(literal)}");
            }

            if (rule.Options.PatternSuffix is { } suffix)
            {
                FuzzAssert.True(name == suffix || name.EndsWith("." + suffix, StringComparison.Ordinal), $"The pattern {FuzzAssert.Format(rule.PatternText)} matches {FuzzAssert.Format(name)}, which is not under the suffix it is indexed by ({FuzzAssert.Format(suffix)})");
            }
        }
    }

    [GeneratedRegex(@"(?<address>[0-9]+\.[0-9]+\.[0-9]+\.[0-9]+)/[0-9]+", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex ClientNetworkRegex();

    private static void CheckRule(DnsFilterRule rule, DnsFilterListFormat format)
    {
        FuzzAssert.True(rule.Action is DnsFilterAction.Block or DnsFilterAction.Allow, $"Unexpected rule action {rule.Action}");
        var kinds = (rule.ExactDomain is null ? 0 : 1) + (rule.DomainSuffix is null ? 0 : 1) + (rule.PatternText is null ? 0 : 1);
        FuzzAssert.Equal(1, kinds, $"A rule must match an exact domain, a suffix or a pattern: {FuzzAssert.Format(rule.OriginalText)}");
        foreach (var domain in new[] { rule.ExactDomain, rule.DomainSuffix }.Concat(rule.DenyAllowDomains ?? []))
        {
            if (domain is not null)
            {
                FuzzAssert.True(DnsDomainName.TryNormalize(domain, out var normalized) && normalized == domain, $"The rule {FuzzAssert.Format(rule.OriginalText)} holds the name {FuzzAssert.Format(domain)}, which is not normalized");
            }
        }

        if (rule.Options?.PatternSuffix is { } suffix)
        {
            FuzzAssert.True(DnsDomainName.TryNormalize(suffix, out var normalized) && normalized == suffix, $"The pattern suffix {FuzzAssert.Format(suffix)} is not normalized");
        }

        foreach (var spec in rule.Options?.ClientSpecs ?? [])
        {
            // An IPv6 network can be the IPv4-mapped form of an IPv4 network
            if (spec.Network is { BaseAddress.AddressFamily: AddressFamily.InterNetwork } network && !rule.OriginalText.Contains(':', StringComparison.Ordinal))
            {
                FuzzAssert.True(
                    ClientNetworkRegex().Matches(rule.OriginalText).Any(match => IPAddress.TryParse(match.Groups["address"].Value, out var address) && address.ToString() == match.Groups["address"].Value && IPNetwork.TryParse(match.Value, out var expected) && expected.Equals(network)),
                    $"The rule {FuzzAssert.Format(rule.OriginalText)} holds the network {network}, which is not in its text");
            }
        }

        FuzzAssert.True(rule.AllowedDnsTypes is null || rule.AllowedDnsTypes.Count > 0, "An empty $dnstype would match nothing");
        if (format is not DnsFilterListFormat.AdBlock)
        {
            FuzzAssert.True(rule.Action is DnsFilterAction.Block && rule.ExactDomain is not null && !rule.IsImportant && !rule.IsBadFilter && rule.Rewrite is null, "A hosts or domains rule blocks an exact domain");
        }
    }

    /// <summary>A rule that is not scoped to some clients matches the domain it names (and a subdomain for a suffix rule) on its own.</summary>
    private static bool CheckRuleMatchesItsDomain(DnsFilterRule rule)
    {
        var domain = rule.ExactDomain ?? rule.DomainSuffix;
        if (domain is null || rule.IsBadFilter || rule.IsRewriteException || rule.Options?.ClientSpecs is not null || rule.Options?.TagSpec is not null || rule.DenyAllowDomains is not null)
            return false;

        var queryType = rule.AllowedDnsTypes?.First() ?? DnsFilterQueryType.A;
        if (rule.ExcludedDnsTypes is not null && rule.ExcludedDnsTypes.Contains(queryType))
            return false;

        var ruleSet = new DnsFilterRuleSet();
        ruleSet.Add(rule);
        var engine = new DnsFilterEngine(ruleSet);
        FuzzAssert.True(ReferenceEquals(rule, engine.Evaluate(domain, queryType).MatchingRule), $"The rule {FuzzAssert.Format(rule.OriginalText)} must match {FuzzAssert.Format(domain)}");
        FuzzAssert.True(ReferenceEquals(rule, engine.Evaluate(domain.ToUpperInvariant(), queryType).MatchingRule), $"The rule {FuzzAssert.Format(rule.OriginalText)} must match {FuzzAssert.Format(domain)} ignoring case");
        if (rule.DomainSuffix is not null && domain.Length + 2 <= DnsMessageText.MaxNameTextLength)
        {
            FuzzAssert.True(ReferenceEquals(rule, engine.Evaluate("a." + domain, queryType).MatchingRule), $"The rule {FuzzAssert.Format(rule.OriginalText)} must match the subdomains of {FuzzAssert.Format(domain)}");
        }

        return true;
    }

    private static string Describe(DnsFilterParseResult result)
    {
        var builder = new StringBuilder();
        builder.Append(CultureInfo.InvariantCulture, $"Format: {result.Format}\n");
        foreach (var rule in result.Rules)
        {
            builder.Append(CultureInfo.InvariantCulture, $"Rule: {FuzzText.Escape(rule.OriginalText)} {rule.Action} exact={rule.ExactDomain} suffix={rule.DomainSuffix} pattern={rule.PatternText} key={rule.BadFilterKey}\n");
        }

        foreach (var diagnostic in result.Diagnostics)
        {
            builder.Append(CultureInfo.InvariantCulture, $"Diagnostic: {diagnostic.LineNumber} {diagnostic.Error} {(diagnostic.Detail is null ? "null" : FuzzText.Escape(diagnostic.Detail))}\n");
        }

        return builder.ToString();
    }

    private static List<string> ReadLines(string text)
    {
        var lines = new List<string>();
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } line)
        {
            lines.Add(line);
        }

        return lines;
    }
}
