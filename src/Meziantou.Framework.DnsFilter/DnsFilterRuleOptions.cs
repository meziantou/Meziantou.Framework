using System.Text.RegularExpressions;

namespace Meziantou.Framework.DnsFilter;

/// <summary>
/// The parts of a <see cref="DnsFilterRule"/> that the rules of a list of domains do not have: a pattern and modifiers.
/// They are in their own object so that such a rule, of which a list can have hundreds of thousands, does not pay for them.
/// </summary>
internal sealed class DnsFilterRuleOptions
{
    public bool IsImportant { get; init; }

    public bool IsBadFilter { get; init; }

    /// <summary>
    /// Gets a value indicating whether the rule is an exception with <c>$dnsrewrite</c>, which cancels
    /// rewrites instead of allowing the domain.
    /// </summary>
    public bool IsRewriteException { get; init; }

    /// <summary>Gets the regular expression of a <c>/regex/</c> rule.</summary>
    public Regex? Pattern { get; init; }

    /// <summary>Gets the pattern of a rule that contains <c>*</c>.</summary>
    public DnsFilterWildcard? Wildcard { get; init; }

    /// <summary>
    /// Gets a literal that every name the regular expression matches contains, used to skip the
    /// expression for the overwhelming majority of queries. <see langword="null"/> when no useful
    /// literal could be extracted.
    /// </summary>
    public string? RequiredLiteral { get; init; }

    /// <summary>
    /// Gets the concrete multi-label domain suffix a wildcard pattern is anchored on
    /// (<c>aliyuncs.com</c> for <c>||ad-host-backup-*.aliyuncs.com^</c>), which lets the engine
    /// reach the rule through the parent-domain walk instead of testing it against every query.
    /// <see langword="null"/> when no such suffix exists.
    /// </summary>
    public string? PatternSuffix { get; init; }

    /// <summary>
    /// Gets the <see cref="DnsFilterRule.BadFilterKey"/> of the rules whose key cannot be derived from
    /// their pattern: rules with modifiers, and rules created by <see cref="DnsFilterRule.CreateBlock"/>
    /// or <see cref="DnsFilterRule.CreateAllow"/>.
    /// </summary>
    public string? ExplicitBadFilterKey { get; init; }

    public IReadOnlyCollection<DnsFilterQueryType>? AllowedDnsTypes { get; init; }

    public IReadOnlyCollection<DnsFilterQueryType>? ExcludedDnsTypes { get; init; }

    public IReadOnlyCollection<string>? DenyAllowDomains { get; init; }

    public DnsFilterRewriteRule? Rewrite { get; init; }

    public IReadOnlyList<DnsFilterClientSpec>? ClientSpecs { get; init; }

    public DnsFilterTagSpec? TagSpec { get; init; }
}
