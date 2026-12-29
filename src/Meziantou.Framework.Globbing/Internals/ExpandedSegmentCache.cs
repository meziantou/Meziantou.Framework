namespace Meziantou.Framework.Globbing.Internals;

/// <summary>
///     Shares the path segments between the patterns that a <see cref="GlobDialect.Standard"/> pattern expands into. These
///     patterns repeat the text around the expanded braces, so most of their path segments are the same.
/// </summary>
/// <remarks>The segments are immutable, and they only depend on their text and on the options of the pattern.</remarks>
internal sealed class ExpandedSegmentCache
{
    private readonly Dictionary<string, (Segment Segment, bool MatchLeadingDot)>.AlternateLookup<ReadOnlySpan<char>> _segments = new Dictionary<string, (Segment Segment, bool MatchLeadingDot)>(StringComparer.Ordinal).GetAlternateLookup<ReadOnlySpan<char>>();

    /// <summary>Gets the path segment that starts <paramref name="pattern"/>.</summary>
    /// <param name="length">The number of characters of the segment, without the separator that follows it.</param>
    public bool TryGet(ReadOnlySpan<char> pattern, [NotNullWhen(true)] out Segment? segment, out bool matchLeadingDot, out int length)
    {
        // The text of a segment never holds a '/': a brace expression that holds one is expanded, and a bracket
        // expression that holds one is invalid
        length = pattern.IndexOf('/');
        if (length < 0)
        {
            length = pattern.Length;
        }

        var result = _segments.TryGetValue(pattern[..length], out var value);
        (segment, matchLeadingDot) = value;
        return result;
    }

    /// <param name="text">The text of the segment, without the separator that follows it.</param>
    public void Add(ReadOnlySpan<char> text, Segment segment, bool matchLeadingDot)
    {
        // The '\' of an escaped separator is not part of the segment, and a '\' at the end of the pattern is invalid
        if (text is [.., '\\'])
            return;

        _segments[text] = (segment, matchLeadingDot);
    }
}
