using Meziantou.Framework.Globbing.Internals;

namespace Meziantou.Framework.Globbing;

public sealed partial class Glob
{
    internal GlobMatchType MatchType => _matchType;

    /// <summary>
    ///     Determines whether the pattern matches every path below a directory, which lets an enumeration skip a
    ///     directory that an exclude pattern removes as a whole. The answer is conservative: <see cref="DirectoryContentMatch.None"/>
    ///     only means that the pattern was not proven to match everything.
    /// </summary>
    /// <param name="folderPath">The parent of the directory, or the whole path of the directory.</param>
    /// <param name="filename">The name of the directory, or an empty span when <paramref name="folderPath"/> holds the whole path.</param>
    internal DirectoryContentMatch MatchesDirectoryContent(ReadOnlySpan<char> folderPath, ReadOnlySpan<char> filename)
    {
        if (!_pathSeparatorAware)
            return DirectoryContentMatch.None;

        var pathReader = new PathReader(folderPath, filename, PathItemType.Directory, slashSeparatorOnly: _slashSeparatorOnly);
        if (!_requiresWildcardProgress)
            return MatchesDirectoryContent(pathReader, 0, default(WildcardProgress));

        using var progress = new WildcardProgress(_segments.Length, stackalloc int[WildcardProgress.StackSegmentCount]);
        return MatchesDirectoryContent(pathReader, 0, in progress);
    }

    private DirectoryContentMatch MatchesDirectoryContent(PathReader pathReader, int start, scoped in WildcardProgress progress)
    {
        var patternSegments = _segments;
        var matchLeadingDot = _matchLeadingDot;
        for (var i = start; i < patternSegments.Length; i++)
        {
            // The directory is fully consumed: what is left of the pattern must match any path below it
            if (pathReader.IsEndOfPath)
                return MatchesAnyNonEmptyPath(patternSegments.AsSpan(i), matchLeadingDot.AsSpan(i));

            var patternSegment = patternSegments[i];
            switch (patternSegment)
            {
                case RecursiveMatchAllSegment:
                {
                    // '**' consumes any number of segments of the directory. Matching one alignment is enough, as
                    // matching a path only needs one, so the strongest result wins. When this '**' already tried a
                    // position, it also tried every following one, and gave the result to its caller.
                    var result = DirectoryContentMatch.None;
                    if (progress.IsTried(i, pathReader.RemainingLength))
                        return result;

                    while (!pathReader.IsEndOfPath)
                    {
                        if (i + 1 < patternSegments.Length)
                        {
                            result = Max(result, MatchesDirectoryContent(pathReader, i + 1, in progress));
                            if (result is DirectoryContentMatch.All)
                                return result;
                        }

                        if (!CanMatchLeadingDot(pathReader, matchLeadingDot[i]))
                        {
                            progress.SetTried(i, pathReader.RemainingLength);
                            return result;
                        }

                        pathReader.ConsumeSegment();
                    }

                    progress.SetTried(i, pathReader.RemainingLength);
                    return Max(result, MatchesAnyNonEmptyPath(patternSegments.AsSpan(i), matchLeadingDot.AsSpan(i)));
                }

                // These segments consume the rest of the path, whatever it holds
                case MatchNonEmptyTextSegment:
                case DirectoryContentSegment when ReferenceEquals(patternSegment, DirectoryContentSegment.IncludingContent):
                case PathOrContentSegment:
                    return CanMatchLeadingDot(pathReader, matchLeadingDot[i]) ? DirectoryContentMatch.All : DirectoryContentMatch.None;

                // The other segments that consume several path segments depend on the path below the directory
                case { IsRecursiveMatchAll: true }:
                    return DirectoryContentMatch.None;
            }

            if (!CanMatchLeadingDot(pathReader, matchLeadingDot[i]))
                return DirectoryContentMatch.None;

            if (!patternSegment.IsMatch(ref pathReader) || !pathReader.IsEndOfCurrentSegment)
                return DirectoryContentMatch.None;

            pathReader.ConsumeEndOfSegment();
        }

        // The pattern stops at the directory or above it, so it matches nothing below the directory
        return DirectoryContentMatch.None;

        static DirectoryContentMatch Max(DirectoryContentMatch left, DirectoryContentMatch right) => left > right ? left : right;
    }

    // Whether the segments match any path made of one or more segments
    private static DirectoryContentMatch MatchesAnyNonEmptyPath(ReadOnlySpan<Segment> patternSegments, ReadOnlySpan<bool> matchLeadingDot)
    {
        var allowsLeadingDot = patternSegments switch
        {
            [RecursiveMatchAllSegment] => matchLeadingDot[0],
            [MatchNonEmptyTextSegment] => matchLeadingDot[0],
            [DirectoryContentSegment segment] when ReferenceEquals(segment, DirectoryContentSegment.IncludingContent) => matchLeadingDot[0],
            [PathOrContentSegment] => matchLeadingDot[0],
            [RecursiveMatchAllSegment, MatchAllSegment] => matchLeadingDot[0] && matchLeadingDot[1],
            _ => (bool?)null,
        };

        return allowsLeadingDot switch
        {
            null => DirectoryContentMatch.None,
            true => DirectoryContentMatch.All,
            false => DirectoryContentMatch.AllExceptLeadingDot,
        };
    }
}
