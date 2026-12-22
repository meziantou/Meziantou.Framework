using System.Buffers;

namespace Meziantou.Framework.RobotsTxt;

/// <summary>
/// Represents a group of directives in a <c>robots.txt</c> file that applies to one or more user-agents.
/// </summary>
/// <remarks>
/// A group consists of one or more <c>User-agent</c> lines followed by <c>Allow</c>, <c>Disallow</c>,
/// and optional <c>Crawl-delay</c> directives.
/// </remarks>
public sealed class RobotsGroup
{
    // The rules in the order they are tested, created by the first check: most groups of a file are for other agents
    private RobotsRule[]? _rulesByPrecedence;

    internal RobotsGroup(IReadOnlyList<string> userAgents, IReadOnlyList<RobotsRule> rules, TimeSpan? crawlDelay)
    {
        UserAgents = userAgents;
        Rules = rules;
        CrawlDelay = crawlDelay;
    }

    /// <summary>Gets the user-agent tokens this group applies to (e.g. <c>"Googlebot"</c>, <c>"*"</c>).</summary>
    public IReadOnlyList<string> UserAgents { get; }

    /// <summary>Gets the ordered list of <c>Allow</c> and <c>Disallow</c> rules in this group.</summary>
    public IReadOnlyList<RobotsRule> Rules { get; }

    /// <summary>
    /// Gets the crawl delay specified by a <c>Crawl-delay</c> directive in this group,
    /// or <see langword="null"/> if none was specified.
    /// </summary>
    public TimeSpan? CrawlDelay { get; }

    /// <summary>
    /// Determines whether this group applies to the given <paramref name="userAgent"/>.
    /// </summary>
    /// <remarks>
    /// The comparison is case-insensitive. A group with user-agent <c>*</c> matches any agent.
    /// </remarks>
    public bool Matches(string userAgent)
    {
        ArgumentNullException.ThrowIfNull(userAgent);

        foreach (var agent in UserAgents)
        {
            if (agent == "*" || agent.Equals(userAgent, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Determines whether the given <paramref name="path"/> is allowed by the rules in this group.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The most specific (longest <see cref="RobotsRule.Value"/>) matching rule wins. The length is in UTF-8 octets,
    /// and a percent-encoded octet counts as one.
    /// When two matching rules have equal specificity, <see cref="RobotsRuleKind.Allow"/> takes precedence.
    /// </para>
    /// <para>
    /// An empty <c>Disallow</c> path is treated as "allow all" and only matches when no other rule matches.
    /// If no rule matches the path, access is allowed.
    /// </para>
    /// <para>
    /// The cost grows with the length of the rules multiplied by the length of the path. When both come from a site that is
    /// not trusted, reject the paths that are longer than what the crawler needs.
    /// </para>
    /// <para>
    /// Only the rules are evaluated: <see cref="RobotsFile.IsAllowed(string, string)"/> also allows <c>/robots.txt</c>.
    /// </para>
    /// </remarks>
    /// <param name="path">The URL path (and optional query string) to check.</param>
    /// <returns><see langword="true"/> if access is allowed; <see langword="false"/> if it is disallowed.</returns>
    public bool IsAllowed(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return IsAllowed(path.AsSpan());
    }

    /// <summary>
    /// Determines whether the given <paramref name="path"/> is allowed by the rules in this group.
    /// </summary>
    public bool IsAllowed(ReadOnlySpan<char> path)
    {
        var bufferLength = RobotsPath.GetStackBufferLength(path);
        Span<ushort> tokens = stackalloc ushort[bufferLength];
        if (RobotsPath.TryNormalizePath(path, stackalloc byte[bufferLength], tokens, out var tokenCount))
            return IsAllowedNormalized(tokens[..tokenCount]);

        return IsAllowedPooled(path);
    }

    private bool IsAllowedPooled(ReadOnlySpan<char> path)
    {
        var tokens = RobotsPath.RentNormalizedPath(path, out var tokenCount);
        try
        {
            return IsAllowedNormalized(tokens.AsSpan(0, tokenCount));
        }
        finally
        {
            ArrayPool<ushort>.Shared.Return(tokens);
        }
    }

    private bool IsAllowedNormalized(ReadOnlySpan<ushort> normalizedPath)
    {
        // Concurrent calls can create the array several times, with the same content
        var rules = _rulesByPrecedence ??= GetRulesByPrecedence();
        var queryIndex = RobotsRule.GetQueryIndex(normalizedPath);
        foreach (var rule in rules)
        {
            if (rule.MatchesNormalized(normalizedPath, queryIndex))
                return rule.Kind == RobotsRuleKind.Allow;
        }

        return true;
    }

    /// <summary>Gets the rules from the most specific to the least specific, so the first one that matches wins.</summary>
    private RobotsRule[] GetRulesByPrecedence()
    {
        // An empty Disallow is the special "allow everything" sentinel, so it is not a rule to match
        var rules = Rules.Where(rule => rule.Kind != RobotsRuleKind.Disallow || rule.Value.Length > 0).ToArray();
        Array.Sort(rules, static (x, y) =>
        {
            var result = y.Specificity.CompareTo(x.Specificity);
            return result != 0 ? result : (x.Kind == RobotsRuleKind.Allow ? 0 : 1).CompareTo(y.Kind == RobotsRuleKind.Allow ? 0 : 1);
        });

        return rules;
    }

    /// <inheritdoc/>
    public override string ToString() => $"User-agent: {string.Join(", ", UserAgents)}";
}
