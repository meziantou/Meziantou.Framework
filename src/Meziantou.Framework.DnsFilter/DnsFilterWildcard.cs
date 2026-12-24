using System.Text.RegularExpressions;

namespace Meziantou.Framework.DnsFilter;

/// <summary>
/// The pattern of a rule that contains <c>*</c>. It is matched without a regular expression: the literals between the
/// wildcards are searched from left to right, so the time is bounded by the length of the name and of the pattern,
/// whatever the number of wildcards.
/// </summary>
internal sealed class DnsFilterWildcard
{
    private readonly string _first;
    private readonly string[] _middle;
    private readonly string _last;
    private readonly bool _matchSubdomains;

    /// <param name="pattern">The pattern, without its anchors. It must be ASCII and contain at least one <c>*</c>.</param>
    /// <param name="matchSubdomains">Whether the pattern starts with <c>||</c>: it can match from the start of any label.</param>
    public DnsFilterWildcard(string pattern, bool matchSubdomains)
    {
        var literals = pattern.ToLowerInvariant().Split('*');
        _first = literals[0];
        _middle = [.. literals.AsSpan()[1..^1].ToArray().Where(literal => literal.Length > 0)];
        _last = literals[^1];
        _matchSubdomains = matchSubdomains;

        // The equivalent regular expression, for the diagnostics and the identity of the rule.
        // '||X' matches X itself and anything under it; every other form is matched against the
        // whole name, since a DNS query carries nothing but a name to anchor against.
        var escaped = Regex.Escape(pattern).Replace("\\*", ".*", StringComparison.Ordinal);
        RegexText = (matchSubdomains ? "^(?:.*\\.)?" : "^") + escaped + "$";
    }

    public string RegexText { get; }

    public bool IsMatch(string name)
    {
        // Each literal is followed by a wildcard, so its leftmost position leaves the most text to the next ones
        var position = FindFirst(name);
        if (position < 0)
            return false;

        position += _first.Length;
        foreach (var literal in _middle)
        {
            var index = name.IndexOf(literal, position, StringComparison.Ordinal);
            if (index < 0)
                return false;

            position = index + literal.Length;
        }

        return name.Length - position >= _last.Length && name.EndsWith(_last, StringComparison.Ordinal);
    }

    private int FindFirst(string name)
    {
        if (name.StartsWith(_first, StringComparison.Ordinal))
            return 0;

        if (!_matchSubdomains)
            return -1;

        var dotIndex = -1;
        while ((dotIndex = name.IndexOf('.', dotIndex + 1, StringComparison.Ordinal)) >= 0)
        {
            if (name.AsSpan(dotIndex + 1).StartsWith(_first, StringComparison.Ordinal))
                return dotIndex + 1;
        }

        return -1;
    }
}
