using System.Buffers;

namespace Meziantou.Framework.RobotsTxt;

/// <summary>
/// Represents a single <c>Allow</c> or <c>Disallow</c> directive in a <c>robots.txt</c> file.
/// </summary>
/// <remarks>
/// Path patterns support Google's wildcard extensions:
/// <list type="bullet">
///   <item><description><c>*</c> matches any sequence of characters (zero or more).</description></item>
///   <item><description><c>$</c> at the end of the pattern anchors the match to the end of the path.</description></item>
/// </list>
/// <para>
/// The pattern and the path are compared after normalizing their percent-encoding, as required by RFC 9309
/// section 2.2.2, so <c>/caf%C3%A9</c> and <c>/café</c> are equivalent. An encoded <c>/</c>, <c>?</c>,
/// <c>&amp;</c> or <c>=</c> differs from the unencoded character, except <c>/</c> and <c>?</c> in the query.
/// Use <c>%2A</c> and <c>%24</c> to match a literal <c>*</c> and a final <c>$</c>.
/// </para>
/// </remarks>
public sealed class RobotsRule
{
    private readonly ushort[] _pattern;
    private readonly bool _endAnchor;
    private readonly bool _hasWildcard;

    public RobotsRule(RobotsRuleKind kind, string value)
    {
        Kind = kind;
        Value = value;

        // Strip the trailing '$' before decoding, so an encoded '$' is never an anchor.
        var pattern = value.AsSpan();
        _endAnchor = pattern.EndsWith('$');
        if (_endAnchor)
            pattern = pattern[..^1];

        _pattern = RobotsPath.NormalizePattern(pattern);
        _hasWildcard = _pattern.AsSpan().Contains(RobotsPath.Wildcard);
    }

    /// <summary>Gets whether this rule allows or disallows access.</summary>
    public RobotsRuleKind Kind { get; }

    /// <summary>Gets the raw path pattern as it appears in the <c>robots.txt</c> file.</summary>
    public string Value { get; }

    /// <summary>Gets the number of octets of the pattern, where a percent-encoded octet counts as one.</summary>
    internal int Specificity => _pattern.Length + (_endAnchor ? 1 : 0);

    /// <summary>
    /// Determines whether the given <paramref name="path"/> matches this rule's pattern,
    /// using Google's wildcard semantics (<c>*</c> and <c>$</c>).
    /// </summary>
    /// <param name="path">The URL path (and optional query string) to test.</param>
    /// <returns><see langword="true"/> if <paramref name="path"/> matches; otherwise <see langword="false"/>.</returns>
    public bool Matches(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return Matches(path.AsSpan());
    }

    /// <summary>
    /// Determines whether the given <paramref name="path"/> matches this rule's pattern,
    /// using Google's wildcard semantics (<c>*</c> and <c>$</c>).
    /// </summary>
    public bool Matches(ReadOnlySpan<char> path)
    {
        var bufferLength = RobotsPath.GetStackBufferLength(path);
        Span<ushort> tokens = stackalloc ushort[bufferLength];
        if (RobotsPath.TryNormalizePath(path, stackalloc byte[bufferLength], tokens, out var tokenCount))
            return MatchesNormalized(tokens[..tokenCount]);

        return MatchesPooled(path);
    }

    private bool MatchesPooled(ReadOnlySpan<char> path)
    {
        var tokens = RobotsPath.RentNormalizedPath(path, out var tokenCount);
        try
        {
            return MatchesNormalized(tokens.AsSpan(0, tokenCount));
        }
        finally
        {
            ArrayPool<ushort>.Shared.Return(tokens);
        }
    }

    // An empty Disallow means "allow everything"; callers handle the semantic,
    // but an empty pattern still matches the empty prefix (all paths start with "").
    internal bool MatchesNormalized(ReadOnlySpan<ushort> path) => WildcardMatch(_pattern, path, _endAnchor, _hasWildcard);

    // Iterative wildcard matcher supporting '*' (any sequence) and an end anchor.
    private static bool WildcardMatch(ReadOnlySpan<ushort> pattern, ReadOnlySpan<ushort> path, bool endAnchor, bool hasWildcard)
    {
        // Fast path: no wildcards.
        if (!hasWildcard)
        {
            if (endAnchor ? path.Length != pattern.Length : path.Length < pattern.Length)
                return false;

            for (var i = 0; i < pattern.Length; i++)
            {
                if (!RobotsPath.TokenEquals(pattern[i], path[i]))
                    return false;
            }

            return true;
        }

        var pLen = pattern.Length;
        var sLen = path.Length;

        // patternIdx and pathIdx walk through segments split by '*'.
        var pi = 0; // index into pattern
        var si = 0; // index into path

        var starPatternIdx = -1;
        var starPathIdx = -1;

        while (si < sLen)
        {
            if (pi < pLen && pattern[pi] != RobotsPath.Wildcard)
            {
                if (RobotsPath.TokenEquals(pattern[pi], path[si]))
                {
                    pi++;
                    si++;
                }
                else if (starPatternIdx >= 0)
                {
                    // Backtrack: the '*' absorbs one more character.
                    starPathIdx++;
                    si = starPathIdx;
                    pi = starPatternIdx + 1;
                }
                else
                {
                    return false;
                }
            }
            else if (pi < pLen && pattern[pi] == RobotsPath.Wildcard)
            {
                starPatternIdx = pi;
                starPathIdx = si;
                pi++;
                // '*' initially matches zero characters.
            }
            else if (starPatternIdx >= 0)
            {
                starPathIdx++;
                si = starPathIdx;
                pi = starPatternIdx + 1;
            }
            else
            {
                return false;
            }

            // For prefix matching (no end-anchor), once the pattern is fully consumed
            // the match succeeds regardless of any remaining path characters.
            if (!endAnchor && pi == pLen)
                return true;
        }

        // Consume any trailing '*' in the pattern.
        while (pi < pLen && pattern[pi] == RobotsPath.Wildcard)
            pi++;

        var fullPatternConsumed = pi == pLen;

        if (!fullPatternConsumed)
            return false;

        // If end-anchored, the entire path must have been consumed.
        if (endAnchor)
            return si == sLen;

        // Otherwise a prefix match is sufficient (standard robots.txt semantics).
        return true;
    }

    /// <inheritdoc/>
    public override string ToString() => $"{Kind}: {Value}";
}
