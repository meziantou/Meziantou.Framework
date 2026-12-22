using System.Buffers;
using System.Runtime.InteropServices;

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

    // The pattern to compare with the query of a path. It is the same array as _pattern, unless the pattern has an encoded '/' or '?'
    private readonly ushort[] _queryPattern;
    private readonly bool _endAnchor;

    // The non-empty texts between the wildcards, or null when the pattern has no wildcard
    private readonly Segment[]? _segments;

    // The number of tokens that are not wildcards: a shorter path cannot match
    private readonly int _minPathLength;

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
        _queryPattern = RobotsPath.ToQueryPattern(_pattern);

        var wildcardCount = _pattern.AsSpan().Count(RobotsPath.Wildcard);
        _minPathLength = _pattern.Length - wildcardCount;
        if (wildcardCount > 0)
            _segments = GetSegments(_pattern);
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
    internal bool MatchesNormalized(ReadOnlySpan<ushort> path) => MatchesNormalized(path, GetQueryIndex(path));

    internal bool MatchesNormalized(ReadOnlySpan<ushort> path, int queryIndex)
    {
        if (path.Length < _minPathLength)
            return false;

        if (_segments is null)
            return (!_endAnchor || path.Length == _pattern.Length) && IsMatchAt(new Segment(0, _pattern.Length), path, 0, queryIndex);

        ReadOnlySpan<Segment> segments = _segments;
        var position = 0;

        // The text before the first '*' is at the start of the path
        if (_pattern[0] != RobotsPath.Wildcard)
        {
            if (!IsMatchAt(segments[0], path, 0, queryIndex))
                return false;

            position = segments[0].Length;
            segments = segments[1..];
        }

        // The text after the last '*' is at the end of the path when the pattern ends with '$'. When this text is empty, the
        // '*' matches the end of the path.
        if (_endAnchor && _pattern[^1] != RobotsPath.Wildcard)
        {
            // The path is long enough for all the texts, so this one does not overlap the first one
            var start = path.Length - segments[^1].Length;
            if (!IsMatchAt(segments[^1], path, start, queryIndex))
                return false;

            path = path[..start];
            segments = segments[..^1];
        }

        // Taking the first occurrence of each text leaves the most characters to the next ones, so there is no need to go back
        foreach (var segment in segments)
        {
            var index = IndexOf(segment, path, position, queryIndex);
            if (index < 0)
                return false;

            position = index + segment.Length;
        }

        return true;
    }

    /// <summary>Gets the index of the <c>?</c> that starts the query, or the length of the path when it has no query.</summary>
    internal static int GetQueryIndex(ReadOnlySpan<ushort> path)
    {
        // An encoded '?' has another token, so the first '?' is the start of the query
        var index = path.IndexOf('?');
        return index < 0 ? path.Length : index;
    }

    private static Segment[] GetSegments(ReadOnlySpan<ushort> pattern)
    {
        var segments = new List<Segment>();
        foreach (var range in pattern.Split(RobotsPath.Wildcard))
        {
            var (start, length) = range.GetOffsetAndLength(pattern.Length);
            if (length > 0)
                segments.Add(new Segment(start, length));
        }

        return [.. segments];
    }

    private bool IsMatchAt(Segment segment, ReadOnlySpan<ushort> path, int start, int queryIndex)
    {
        path = path.Slice(start, segment.Length);

        // The '?' that starts the query is compared as a part of the path, where its encoding is significant
        var pathPartLength = Math.Clamp(queryIndex + 1 - start, 0, segment.Length);
        return path[..pathPartLength].SequenceEqual(_pattern.AsSpan(segment.Start, pathPartLength))
            && path[pathPartLength..].SequenceEqual(_queryPattern.AsSpan(segment.Start + pathPartLength, segment.Length - pathPartLength));
    }

    /// <summary>Gets the index of the first occurrence of a text in the path, from <paramref name="start"/>.</summary>
    private int IndexOf(Segment segment, ReadOnlySpan<ushort> path, int start, int queryIndex)
    {
        var text = _pattern.AsSpan(segment.Start, segment.Length);
        if (ReferenceEquals(_pattern, _queryPattern))
        {
            // The text is the same in the path and in the query
            var index = path[start..].IndexOf(text);
            return index < 0 ? -1 : start + index;
        }

        if (start <= queryIndex)
        {
            // The part before the query has no '?', so only a text without '?' can be in it
            var pathPart = path[..Math.Min(queryIndex, path.Length)];
            var index = start < pathPart.Length ? pathPart[start..].IndexOf(text) : -1;
            if (index >= 0)
                return start + index;

            // When the text overlaps the start of the query, its first '?' is there: this leaves a single position to compare
            var questionMarkIndex = text.IndexOf('?');
            if (questionMarkIndex >= 0)
            {
                var candidate = queryIndex - questionMarkIndex;
                if (candidate >= start && path.Length - candidate >= segment.Length && IsMatchAt(segment, path, candidate, queryIndex))
                    return candidate;
            }

            start = queryIndex + 1;
        }

        if (start >= path.Length)
            return -1;

        var indexInQuery = path[start..].IndexOf(_queryPattern.AsSpan(segment.Start, segment.Length));
        return indexInQuery < 0 ? -1 : start + indexInQuery;
    }

    /// <inheritdoc/>
    public override string ToString() => $"{Kind}: {Value}";

    /// <summary>A text of the pattern, without wildcards.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Segment(int Start, int Length);
}
