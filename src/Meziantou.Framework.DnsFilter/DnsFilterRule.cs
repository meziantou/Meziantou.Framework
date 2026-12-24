using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Meziantou.Framework.DnsFilter;

/// <summary>
/// Represents a single parsed DNS filter rule.
/// </summary>
public sealed class DnsFilterRule
{
    // A list can have hundreds of thousands of rules, and almost all of them only have a domain. So the text of the usual
    // forms is not kept but created from the domain, and everything else is in an optional object.
    private readonly string? _text;
    private readonly string? _domain;
    private readonly DnsFilterRuleOptions? _options;
    private readonly DnsFilterAction _action;
    private readonly bool _isSuffix;
    private readonly TextForm _textForm;

    private DnsFilterRule(DnsFilterAction action, string? domain, bool isSuffix, TextForm textForm, string? text, DnsFilterRuleOptions? options)
    {
        Debug.Assert(domain is not null || options?.Pattern is not null || options?.Wildcard is not null, "A rule matches an exact domain, a domain suffix or a pattern");

        _action = action;
        _domain = domain;
        _isSuffix = isSuffix;
        _textForm = textForm;
        _text = text;
        _options = options;
    }

    /// <summary>
    /// Gets the original text of the rule as it appeared in the filter list.
    /// </summary>
    /// <remarks>
    /// This is provided for diagnostics only. It is not the rule's identity: use
    /// <see cref="ExactDomain"/>, <see cref="DomainSuffix"/> or <see cref="PatternText"/> to
    /// report what the rule actually matches. The text can be created by each call.
    /// </remarks>
    public string OriginalText => _textForm switch
    {
        TextForm.Domain => _domain!,
        TextForm.DomainSuffix => "||" + _domain + "^",
        TextForm.HostsEntry => _text + " " + _domain,
        _ => _text!,
    };

    /// <summary>
    /// Gets the action to perform when this rule matches. Always
    /// <see cref="DnsFilterAction.Block"/> or <see cref="DnsFilterAction.Allow"/>.
    /// </summary>
    public DnsFilterAction Action => _action;

    /// <summary>
    /// Gets a value indicating whether this rule has the <c>$important</c> modifier,
    /// which elevates its priority above normal rules and exceptions.
    /// </summary>
    public bool IsImportant => _options is { IsImportant: true };

    /// <summary>
    /// Gets a value indicating whether this is a <c>$badfilter</c> rule that
    /// disables another rule matching its pattern and modifiers.
    /// </summary>
    public bool IsBadFilter => _options is { IsBadFilter: true };

    /// <summary>
    /// Gets a value indicating whether this rule is an exception with the <c>$dnsrewrite</c> modifier
    /// (<c>@@||domain^$dnsrewrite</c>). Such a rule does not allow the domain: it cancels the matching
    /// rewrites whose value is <see cref="Rewrite"/>, or all of them when <see cref="Rewrite"/> is
    /// <see langword="null"/>.
    /// </summary>
    public bool IsRewriteException => _options is { IsRewriteException: true };

    /// <summary>
    /// Gets the exact domain this rule matches, or <see langword="null"/> if it does not match by exact domain.
    /// </summary>
    public string? ExactDomain => _isSuffix ? null : _domain;

    /// <summary>
    /// Gets the domain suffix this rule matches (for <c>||domain^</c> style rules that match the
    /// domain and all its subdomains), or <see langword="null"/>.
    /// </summary>
    public string? DomainSuffix => _isSuffix ? _domain : null;

    /// <summary>
    /// Gets the regular expression source this rule matches with, or <see langword="null"/>.
    /// Set for <c>/regex/</c> rules and for patterns containing <c>*</c>.
    /// </summary>
    public string? PatternText => _options is null ? null : _options.Wildcard?.RegexText ?? _options.Pattern?.ToString();

    /// <summary>
    /// Gets the set of DNS query types this rule applies to (from <c>$dnstype</c> modifier).
    /// <see langword="null"/> means the rule applies to all query types.
    /// </summary>
    public IReadOnlyCollection<DnsFilterQueryType>? AllowedDnsTypes => _options?.AllowedDnsTypes;

    /// <summary>
    /// Gets the set of DNS query types this rule does not apply to (from <c>$dnstype=~</c> modifier).
    /// <see langword="null"/> means no types are excluded.
    /// </summary>
    public IReadOnlyCollection<DnsFilterQueryType>? ExcludedDnsTypes => _options?.ExcludedDnsTypes;

    /// <summary>
    /// Gets the set of domains excluded from this rule (from <c>$denyallow</c> modifier).
    /// </summary>
    public IReadOnlyCollection<string>? DenyAllowDomains => _options?.DenyAllowDomains;

    /// <summary>
    /// Gets the rewrite directive for this rule (from <c>$dnsrewrite</c> modifier). When
    /// <see cref="IsRewriteException"/> is <see langword="true"/>, it is the rewrite to cancel.
    /// </summary>
    public DnsFilterRewriteRule? Rewrite => _options?.Rewrite;

    /// <summary>
    /// Gets the pattern and the modifiers of the rule, or <see langword="null"/> for a rule that only has a domain.
    /// </summary>
    internal DnsFilterRuleOptions? Options => _options;

    /// <summary>
    /// Gets the identity of this rule for <c>$badfilter</c> purposes: its pattern and its modifier
    /// set, normalized and order-independent. Two rules that differ only in casing, whitespace or
    /// modifier order share a key.
    /// </summary>
    internal string BadFilterKey
    {
        get
        {
            if (_options?.ExplicitBadFilterKey is { } key)
                return key;

            var (prefix, body) = GetBadFilterKeyParts(Action, ExactDomain, DomainSuffix, PatternText);
            return string.Concat(prefix, body);
        }
    }

    /// <summary>
    /// Returns whether <paramref name="keys"/> contains the <see cref="BadFilterKey"/> of this rule,
    /// without allocating the key when it is derived.
    /// </summary>
    internal bool IsBadFilterKeyIn(HashSet<string>.AlternateLookup<ReadOnlySpan<char>> keys)
    {
        if (_options?.ExplicitBadFilterKey is { } key)
            return keys.Contains(key);

        var (prefix, body) = GetBadFilterKeyParts(Action, ExactDomain, DomainSuffix, PatternText);
        var length = prefix.Length + body.Length;
        var buffer = length <= 512 ? stackalloc char[length] : new char[length];
        prefix.CopyTo(buffer);
        body.CopyTo(buffer[prefix.Length..]);
        return keys.Contains(buffer);
    }

    /// <summary>
    /// Returns the <c>$badfilter</c> key of a parsed rule: <c>@@</c> for an exception, then
    /// <c>e:</c> and the exact domain, <c>s:</c> and the domain suffix, or <c>r:</c> and the
    /// regular expression, then the canonical form of its modifiers.
    /// </summary>
    internal static string CreateBadFilterKey(DnsFilterAction action, string? exactDomain, string? domainSuffix, string? patternText, string canonicalModifiers)
    {
        var (prefix, body) = GetBadFilterKeyParts(action, exactDomain, domainSuffix, patternText);
        return string.Concat(prefix, body, canonicalModifiers);
    }

    private static (string Prefix, string Body) GetBadFilterKeyParts(DnsFilterAction action, string? exactDomain, string? domainSuffix, string? patternText)
    {
        var isAllow = action is DnsFilterAction.Allow;
        if (exactDomain is not null)
            return (isAllow ? "@@e:" : "e:", exactDomain);

        if (domainSuffix is not null)
            return (isAllow ? "@@s:" : "s:", domainSuffix);

        Debug.Assert(patternText is not null, "A rule matches an exact domain, a domain suffix or a pattern");
        return (isAllow ? "@@r:" : "r:", patternText);
    }

    /// <summary>
    /// Creates a rule blocking a single domain, and optionally all of its subdomains.
    /// </summary>
    /// <param name="domain">The domain to block.</param>
    /// <param name="includeSubdomains">When <see langword="true"/>, subdomains are blocked too.</param>
    /// <exception cref="ArgumentException"><paramref name="domain"/> is not a valid domain name.</exception>
    public static DnsFilterRule CreateBlock(string domain, bool includeSubdomains = false)
        => Create(domain, includeSubdomains, DnsFilterAction.Block);

    /// <summary>
    /// Creates an exception rule allowing a single domain, and optionally all of its subdomains.
    /// </summary>
    /// <param name="domain">The domain to allow.</param>
    /// <param name="includeSubdomains">When <see langword="true"/>, subdomains are allowed too.</param>
    /// <exception cref="ArgumentException"><paramref name="domain"/> is not a valid domain name.</exception>
    public static DnsFilterRule CreateAllow(string domain, bool includeSubdomains = false)
        => Create(domain, includeSubdomains, DnsFilterAction.Allow);

    private static DnsFilterRule Create(string domain, bool includeSubdomains, DnsFilterAction action)
    {
        ArgumentNullException.ThrowIfNull(domain);
        if (!DnsDomainName.TryNormalize(domain, out var normalized))
            throw new ArgumentException($"'{domain}' is not a valid domain name.", nameof(domain));

        var text = (action is DnsFilterAction.Allow ? "@@" : "") + (includeSubdomains ? "||" + normalized + "^" : normalized);
        return new DnsFilterRule(action, normalized, includeSubdomains, TextForm.Explicit, text, new DnsFilterRuleOptions { ExplicitBadFilterKey = text });
    }

    /// <summary>
    /// Creates the rule of a hosts entry. The text of the usual form, an address, a space and one name, is not kept.
    /// </summary>
    internal static DnsFilterRule CreateHostsEntry(string text, string address, string domain)
    {
        var isUsualForm = text.Length == address.Length + 1 + domain.Length &&
            text[address.Length] is ' ' &&
            text.StartsWith(address, StringComparison.Ordinal) &&
            text.EndsWith(domain, StringComparison.Ordinal);

        return new DnsFilterRule(DnsFilterAction.Block, domain, isSuffix: false, isUsualForm ? TextForm.HostsEntry : TextForm.Explicit, isUsualForm ? address : text, options: null);
    }

    /// <summary>
    /// Creates a rule that matches a domain, and all its subdomains when <paramref name="isSuffix"/> is <see langword="true"/>.
    /// </summary>
    internal static DnsFilterRule CreateDomain(string text, DnsFilterAction action, string domain, bool isSuffix, DnsFilterRuleOptions? options)
    {
        var form = TextForm.Explicit;
        if (text.Equals(domain, StringComparison.Ordinal))
        {
            form = TextForm.Domain;
        }
        else if (text.Length == domain.Length + 3 &&
            text.StartsWith("||", StringComparison.Ordinal) &&
            text.EndsWith('^', StringComparison.Ordinal) &&
            text.AsSpan(2, domain.Length).SequenceEqual(domain))
        {
            form = TextForm.DomainSuffix;
        }

        return new DnsFilterRule(action, domain, isSuffix, form, form is TextForm.Explicit ? text : null, options);
    }

    /// <summary>Creates a rule that matches with the pattern of <paramref name="options"/>.</summary>
    internal static DnsFilterRule CreatePattern(string text, DnsFilterAction action, DnsFilterRuleOptions options)
        => new(action, domain: null, isSuffix: false, TextForm.Explicit, text, options);

    /// <summary>How <see cref="OriginalText"/> is created.</summary>
    private enum TextForm : byte
    {
        /// <summary><c>_text</c> is the text.</summary>
        Explicit,

        /// <summary>The text is the domain.</summary>
        Domain,

        /// <summary>The text is <c>||domain^</c>.</summary>
        DomainSuffix,

        /// <summary><c>_text</c> is the address of the entry: the text is the address, a space and the domain.</summary>
        HostsEntry,
    }
}
