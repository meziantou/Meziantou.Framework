using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Meziantou.Framework.Globbing.Internals;
using Meziantou.Framework.Globbing.Internals.Segments;

namespace Meziantou.Framework.Globbing;

internal static class GlobParser
{
    // A brace expression whose alternatives hold a '/' is expanded into one pattern per alternative, and the
    // expansions multiply. This bounds the number of patterns that a single pattern can expand into, including the
    // ones that still hold a brace expression to expand.
    private const int MaxExpandedPatternCount = 1024;

    // The number of characters to parse from which the expanded patterns share their segments. Below, parsing the segments
    // again is faster than looking for them.
    private const int MinSharedExpansionLength = 8192;

    // The parser and the matcher recurse once per nested brace expression, per expanded brace expression, and per '**'.
    // These limits keep a pattern from overflowing the stack, which would terminate the process.
    internal const int MaxBraceNestingDepth = 64;
    private const int MaxExpansionDepth = 64;
    private const int MaxRecursiveWildcardCount = 128;

    public static bool TryParse(ReadOnlySpan<char> pattern, GlobDialect dialect, GlobOptions options, [NotNullWhen(true)] out Glob? result, [NotNullWhen(false)] out string? errorMessage)
    {
        return TryParse(pattern, dialect, options, matchGitDirectoryContent: true, out result, out errorMessage);
    }

    /// <param name="matchGitDirectoryContent">
    ///     Whether a gitignore entry ending with a '/' also matches the paths below the directory. A standalone glob
    ///     has to, as it is the only rule the caller evaluates, but a <see cref="GlobCollection"/> built from
    ///     gitignore content resolves an excluded ancestor directory on its own and passes <see langword="false"/> so
    ///     that the same path is not excluded twice, which would let a directory entry outrank a later negation.
    /// </param>
    public static bool TryParse(ReadOnlySpan<char> pattern, GlobDialect dialect, GlobOptions options, bool matchGitDirectoryContent, [NotNullWhen(true)] out Glob? result, [NotNullWhen(false)] out string? errorMessage)
    {
        return TryParse(pattern, dialect, options, matchGitDirectoryContent, expansionDepth: 0, segmentCache: null, out result, out errorMessage);
    }

    /// <param name="expansionDepth">The number of brace expressions that were expanded to give the pattern.</param>
    /// <param name="segmentCache">The segments that the patterns expanded from the same pattern share, if any.</param>
    private static bool TryParse(ReadOnlySpan<char> pattern, GlobDialect dialect, GlobOptions options, bool matchGitDirectoryContent, int expansionDepth, ExpandedSegmentCache? segmentCache, [NotNullWhen(true)] out Glob? result, [NotNullWhen(false)] out string? errorMessage)
    {
        result = null;
        var originalPattern = pattern;
        if (pattern.IsEmpty)
        {
            errorMessage = "The pattern is empty";
            return false;
        }

        var settings = new GlobParserSettings(dialect, options);

        var exclude = false;
        if (settings.SupportsLeadingExclude && pattern[0] == '!')
        {
            exclude = true;
            pattern = pattern[1..];
        }

        var segments = new List<Segment>();
        var matchLeadingDot = new List<bool>();
        var matchType = settings.PathSeparatorAware ? GlobMatchType.File : GlobMatchType.Any;
        var gitMustBeDirectory = false;
        var gitLabMatchesContent = false;

        if (dialect is GlobDialect.Git or GlobDialect.GitHubCodeOwners)
        {
            // gitignore(5) reads an entry in this order: a trailing '/' restricts it to directories, an entry without
            // any other '/' matches a name at any depth, and a leading '/' only anchors the entry to the root.
            if (!pattern.IsEmpty && pattern[^1] == '/')
            {
                gitMustBeDirectory = true;
                pattern = pattern[..^1];

                // What is left must match a whole name, and no name ends with a '/'
                if (!pattern.IsEmpty && pattern[^1] == '/')
                {
                    errorMessage = "the pattern contains an empty path segment, which no path can match";
                    return false;
                }
            }

            if (pattern.IndexOf('/') < 0)
            {
                segments.Add(RecursiveMatchAllSegment.Instance);
                matchLeadingDot.Add(settings.MatchLeadingDot);
            }
            else if (pattern[0] == '/')
            {
                pattern = pattern[1..];
            }

            // A gitignore entry matches a file or a directory with that name. Whether the item must be a directory
            // is decided by DirectoryContentSegment, which knows where the path ends.
            matchType = GlobMatchType.Any;
        }
        else if (dialect is GlobDialect.GitLabCodeOwners)
        {
            // GitLab normalizes the pattern before calling fnmatch: a pattern that does not start with a '/' starts
            // with '/**/', and a pattern that ends with a '/' ends with '/**/*'. The trailing '/' stays in the pattern,
            // where it separates the last segment from the '**/*' added once the pattern is parsed.
            gitLabMatchesContent = pattern[^1] == '/';
            if (pattern[0] == '/')
            {
                pattern = pattern[1..];
            }
            else
            {
                segments.Add(RecursiveMatchAllSegment.Instance);
                matchLeadingDot.Add(settings.MatchLeadingDot);
            }

            matchType = GlobMatchType.Any;
        }
        else if (settings.PathSeparatorAware && !pattern.IsEmpty && settings.IsPatternSeparator(pattern[^1]))
        {
            matchType = GlobMatchType.Directory;
        }

        // The GitLab pattern "/" is normalized to "/**/*"
        if (pattern.IsEmpty && !gitLabMatchesContent)
        {
            errorMessage = "the pattern does not contain any segment";
            return false;
        }

        List<Segment>? subSegments = null;
        var currentSegmentMatchLeadingDot = settings.MatchLeadingDot;
        var isAtPatternStart = true;

        // The positions where the items of the previous bracket expressions start, when an unterminated one is valid
        var bracketItems = settings.ReadsUnterminatedBracketAsLiteral && pattern.Contains('[') ? new bool[pattern.Length] : null;

        // The position of the first character of the current path segment, only set when the segments are shared
        var segmentStart = 0;

        Span<char> sbSpan = stackalloc char[128];
        var currentLiteral = new ValueStringBuilder(sbSpan);
        try
        {
            for (var i = 0; i < pattern.Length; i++)
            {
                if (segmentCache is not null && subSegments is null && currentLiteral.Length == 0)
                {
                    segmentStart = i;
                    if (segmentCache.TryGet(pattern[i..], out var cachedSegment, out var cachedMatchLeadingDot, out var cachedLength))
                    {
                        segments.Add(cachedSegment);
                        matchLeadingDot.Add(cachedMatchLeadingDot);
                        isAtPatternStart = false;

                        // Skip the segment and the separator that follows it
                        i += cachedLength;
                        continue;
                    }
                }

                var c = pattern[i];
                // An escaped separator ('\/', or '%2F' for MSBuild) still separates two segments: escaping an
                // ordinary character yields the character itself.
                var separatorLength = GetSeparatorLength(pattern, i, settings);
                if (separatorLength > 0)
                {
                    var hasSegmentText = subSegments is not null || currentLiteral.Length > 0;
                    if (!TryFinishSegmentAtSeparator(segments, matchLeadingDot, ref subSegments, ref currentLiteral, settings, currentSegmentMatchLeadingDot, isAtPatternStart, out errorMessage))
                        return false;

                    if (hasSegmentText)
                    {
                        segmentCache?.Add(pattern[segmentStart..i], segments[^1], matchLeadingDot[^1]);
                    }

                    currentSegmentMatchLeadingDot = settings.MatchLeadingDot;
                    i += separatorLength - 1;
                    continue;
                }

                isAtPatternStart = false;
                if (dialect is GlobDialect.MSBuild && TryDecodeMsBuildEscape(pattern, i, out var escapedCharacter))
                {
                    AppendLiteral(ref currentLiteral, ref currentSegmentMatchLeadingDot, subSegments, escapedCharacter, settings.MatchLeadingDot);
                    i += 2;
                    continue;
                }

                if (c == '\\' && settings.SupportsEscape)
                {
                    if (i + 1 >= pattern.Length)
                    {
                        if (dialect is GlobDialect.GitLabCodeOwners)
                        {
                            // fnmatch ignores a trailing '\'. After a '/', the last segment stays empty: "a/\" only
                            // matches a path that ends with a '/'.
                            if (subSegments is null && currentLiteral.Length == 0)
                            {
                                segments.Add(EmptySegment.Instance);
                                matchLeadingDot.Add(true);
                            }

                            continue;
                        }

                        errorMessage = "Expecting a character after '\\'";
                        return false;
                    }

                    i++;
                    AppendLiteral(ref currentLiteral, ref currentSegmentMatchLeadingDot, subSegments, pattern[i], settings.MatchLeadingDot);
                    continue;
                }

                var isAtSegmentStart = subSegments is null && currentLiteral.Length == 0;
                if (c == '.' && isAtSegmentStart && settings.NormalizeDotSegments)
                {
                    if (i + 1 < pattern.Length && pattern[i + 1] == '.' && IsEndOfSegment(pattern, i + 2, settings))
                    {
                        if (!TryApplyParentSegment(segments, matchLeadingDot, settings, out errorMessage))
                            return false;

                        // Skip the second '.' and the separator that follows it
                        i += 1 + GetSeparatorLength(pattern, i + 2, settings);
                        continue;
                    }

                    if (IsEndOfSegment(pattern, i + 1, settings))
                    {
                        // Skip the separator that follows the '.'
                        i += GetSeparatorLength(pattern, i + 1, settings);
                        continue;
                    }
                }

                switch (c)
                {
                    case '?':
                        AddSubsegment(ref subSegments, ref currentLiteral, settings.IgnoreCase, settings.AnyCharacterSegment);
                        break;

                    case '*':
                        var starCount = 1;
                        while (i + starCount < pattern.Length && pattern[i + starCount] == '*')
                        {
                            starCount++;
                        }

                        var isWholeSegment = isAtSegmentStart && IsEndOfSegment(pattern, i + starCount, settings);

                        // fnmatch only reads '**' as any number of directories when a '/' follows it
                        var isRecursiveWildcard = dialect is not GlobDialect.GitLabCodeOwners || i + starCount < pattern.Length;
                        if (dialect is GlobDialect.MSBuild && starCount > 1 && !(isWholeSegment && starCount == 2))
                        {
                            errorMessage = "the recursive wildcard '**' must be its own path segment";
                            return false;
                        }

                        if (isWholeSegment)
                        {
                            if (starCount > 1 && isRecursiveWildcard && settings.SupportsRecursiveWildcard && (starCount == 2 || settings.ReadsStarRunAsRecursiveWildcard))
                            {
                                // Merge two consecutive '**' (**/**)
                                if (segments.Count == 0 || segments[^1] is not RecursiveMatchAllSegment)
                                {
                                    segments.Add(RecursiveMatchAllSegment.Instance);
                                    matchLeadingDot.Add(settings.MatchLeadingDot);
                                }
                            }
                            else
                            {
                                segments.Add(MatchAllSegment.Instance);
                                matchLeadingDot.Add(currentSegmentMatchLeadingDot);
                            }

                            // Skip the other stars and the separator that follows them
                            i += starCount - 1 + GetSeparatorLength(pattern, i + starCount, settings);
                            currentSegmentMatchLeadingDot = settings.MatchLeadingDot;
                            break;
                        }

                        // MSBuild reads a file name made of "*.*" as every file, including the ones without an extension
                        if (dialect is GlobDialect.MSBuild && isAtSegmentStart && pattern[i..].SequenceEqual("*.*"))
                        {
                            segments.Add(MatchAllSegment.Instance);
                            matchLeadingDot.Add(currentSegmentMatchLeadingDot);
                            i += 2;
                            break;
                        }

                        i += starCount - 1;

                        // Merge consecutive '*'
                        if (currentLiteral.Length == 0 && subSegments is not null && subSegments.Count > 0 && subSegments[^1] is MatchAllSubSegment)
                            break;

                        AddSubsegment(ref subSegments, ref currentLiteral, settings.IgnoreCase, MatchAllSubSegment.Instance);
                        break;

                    case '{' when settings.SupportsBraceExpression:
                        if (!TryParseAlternation(pattern, i, nestingDepth: 1, settings, out var alternation, out var alternationEnd, out var alternativeRanges, out errorMessage))
                            return false;

                        if (alternation is null)
                        {
                            // An alternative holds a '/' or a '**', whose meaning depends on the text around the
                            // braces: parse the pattern once per alternative instead.
                            return TryExpandAlternation(originalPattern, pattern, i, alternationEnd, alternativeRanges, dialect, options, matchGitDirectoryContent, exclude, expansionDepth, segmentCache, out result, out errorMessage);
                        }

                        AddSubsegment(ref subSegments, ref currentLiteral, settings.IgnoreCase, alternation);
                        i = alternationEnd - 1;
                        break;

                    case '[' when settings.SupportsBracketExpression:
                        switch (ParseBracketExpression(pattern, i, settings, bracketItems, out var bracketExpression, out var bracketExpressionEnd, out errorMessage))
                        {
                            case BracketExpressionParseResult.Parsed:
                                AddSubsegment(ref subSegments, ref currentLiteral, settings.IgnoreCase, bracketExpression);
                                i = bracketExpressionEnd - 1;
                                break;

                            case BracketExpressionParseResult.NotABracketExpression:
                                AppendLiteral(ref currentLiteral, ref currentSegmentMatchLeadingDot, subSegments, c, settings.MatchLeadingDot);
                                break;

                            default:
                                Debug.Assert(errorMessage is not null);
                                return false;
                        }

                        break;

                    default:
                        AppendLiteral(ref currentLiteral, ref currentSegmentMatchLeadingDot, subSegments, c, settings.MatchLeadingDot);
                        break;
                }
            }

            var endsWithSegmentText = subSegments is not null || currentLiteral.Length > 0;
            FinishSegment(segments, matchLeadingDot, ref subSegments, ref currentLiteral, settings.IgnoreCase, currentSegmentMatchLeadingDot, settings.PathSeparatorAware, settings.SlashSeparatorOnly);
            if (endsWithSegmentText)
            {
                segmentCache?.Add(pattern[segmentStart..], segments[^1], matchLeadingDot[^1]);
            }

            if (gitLabMatchesContent)
            {
                // The '**/*' GitLab adds after a pattern that ends with a '/'
                if (segments.Count == 0 || segments[^1] is not RecursiveMatchAllSegment)
                {
                    segments.Add(RecursiveMatchAllSegment.Instance);
                    matchLeadingDot.Add(settings.MatchLeadingDot);
                }

                segments.Add(MatchAllSegment.Instance);
                matchLeadingDot.Add(settings.MatchLeadingDot);
            }

            // '.' and '..' normalization can remove every segment (".", "./", "a/.."). Such a pattern cannot match
            // anything, and a Glob without any segment is not usable, so reject it instead of returning it. A pattern
            // that is only made of separators is rejected as well.
            if (segments.TrueForAll(segment => segment is EmptySegment))
            {
                errorMessage = "the pattern does not contain any segment";
                return false;
            }

            if (gitMustBeDirectory)
            {
                // A gitignore entry ending with a '/' matches the directory itself. Excluding a directory also
                // excludes its content, but re-including one does not re-include its content, so a negated entry
                // never matches the paths below the directory.
                segments.Add(matchGitDirectoryContent && !exclude ? DirectoryContentSegment.IncludingContent : DirectoryContentSegment.DirectoryOnly);
                matchLeadingDot.Add(settings.MatchLeadingDot);
            }
            else if (dialect is GlobDialect.GitHubCodeOwners && segments[^1] is not (MatchAllSegment or RecursiveMatchAllSegment))
            {
                // A CODEOWNERS pattern that matches a directory owns every path below it. A last segment made of a
                // single '*' only matches the names directly in the directory: 'docs/*' does not match 'docs/a/b'.
                segments.Add(PathOrContentSegment.Instance);
                matchLeadingDot.Add(settings.MatchLeadingDot);
            }

            if (segments.Count > MaxRecursiveWildcardCount && segments.Count(segment => segment is RecursiveMatchAllSegment) > MaxRecursiveWildcardCount)
            {
                errorMessage = $"the pattern holds more than {MaxRecursiveWildcardCount} '**'";
                return false;
            }

            errorMessage = null;
            result = CreateGlob(segments, matchLeadingDot, exclude, settings.IgnoreCase, matchType, settings.MatchLeadingDot, settings.PathSeparatorAware, dialect);
            return true;
        }
        finally
        {
            currentLiteral.Dispose();
        }
    }

    private static void AddSubsegment(ref List<Segment>? subSegments, ref ValueStringBuilder currentLiteral, bool ignoreCase, Segment? subSegment)
    {
        subSegments ??= [];
        if (currentLiteral.Length > 0)
        {
            subSegments.Add(new LiteralSegment(currentLiteral.AsSpan().ToString(), ignoreCase));
            currentLiteral.Clear();
        }

        if (subSegment is not null)
        {
            subSegments.Add(subSegment);
        }
    }

    private static void FinishSegment(List<Segment> segments, List<bool> matchLeadingDot, ref List<Segment>? subSegments, ref ValueStringBuilder currentLiteral, bool ignoreCase, bool currentSegmentMatchLeadingDot, bool pathSeparatorAware, bool slashSeparatorOnly)
    {
        if (subSegments is not null)
        {
            if (currentLiteral.Length > 0)
            {
                subSegments.Add(new LiteralSegment(currentLiteral.AsSpan().ToString(), ignoreCase));
                currentLiteral.Clear();
            }

            // An alternation that starts the segment decides whether a leading dot is written in the pattern, but only
            // the alternative the path takes tells: '{.a,b}' matches '.a', and '{.a,}*' does not match '.b'. The
            // segment checks it while matching, so the leading dot must not be rejected before.
            var requiresLiteralLeadingDot = !currentSegmentMatchLeadingDot && CanStartWithLiteralDot(subSegments);
            segments.Add(CreateSegment(subSegments, ignoreCase, pathSeparatorAware, slashSeparatorOnly, restrictsLeadingDot: !currentSegmentMatchLeadingDot, requiresLiteralLeadingDot));
            matchLeadingDot.Add(currentSegmentMatchLeadingDot || requiresLiteralLeadingDot);
            subSegments = null;
        }
        else if (currentLiteral.Length > 0)
        {
            segments.Add(new LiteralSegment(currentLiteral.AsSpan().ToString(), ignoreCase));
            matchLeadingDot.Add(currentSegmentMatchLeadingDot);
            currentLiteral.Clear();
        }
    }

    /// <summary>Whether an alternation that starts the segment can match a leading dot with a '.' written in the pattern.</summary>
    private static bool CanStartWithLiteralDot(IEnumerable<Segment> parts)
    {
        foreach (var part in parts)
        {
            if (part is LiteralSegment literal)
                return literal.Value[0] == '.';

            if (part is not AlternationSegment alternation)
                return false;

            if (Array.Exists(alternation.Alternatives, alternative => CanStartWithLiteralDot(alternative)))
                return true;

            // An alternative that consumes nothing lets the next part provide the dot
            if (!Array.Exists(alternation.Alternatives, CanBeEmptyWithoutWildcard))
                return false;
        }

        return false;

        // Only a literal can consume a leading dot, so an alternative only lets the next part provide it when it
        // consumes nothing without a wildcard.
        static bool CanBeEmptyWithoutWildcard(Segment[] alternative)
        {
            return Array.TrueForAll(alternative, part => part is AlternationSegment nested && Array.Exists(nested.Alternatives, CanBeEmptyWithoutWildcard));
        }
    }

    /// <summary>Parses the brace expression whose '{' is at <paramref name="start"/>.</summary>
    /// <param name="nestingDepth">The number of brace expressions that are open, including this one.</param>
    /// <param name="segment">
    ///     The alternation, or <see langword="null"/> when an alternative holds a '/' or a '**': their meaning depends
    ///     on the text around the braces, so the pattern must be expanded.
    /// </param>
    /// <param name="end">The index of the character that follows the closing '}'.</param>
    /// <param name="alternativeRanges">The start and the end of each alternative in <paramref name="pattern"/>.</param>
    private static bool TryParseAlternation(ReadOnlySpan<char> pattern, int start, int nestingDepth, GlobParserSettings settings, out AlternationSegment? segment, out int end, out List<(int Start, int End)> alternativeRanges, [NotNullWhen(false)] out string? errorMessage)
    {
        segment = null;
        end = start;
        alternativeRanges = [];
        if (nestingDepth > MaxBraceNestingDepth)
        {
            errorMessage = $"the brace expressions are nested more than {MaxBraceNestingDepth} levels deep";
            return false;
        }

        var requiresExpansion = false;
        var alternatives = new List<Segment[]>();
        var parts = new List<Segment>();
        var currentLiteral = new ValueStringBuilder(stackalloc char[64]);
        try
        {
            var alternativeStart = start + 1;
            var i = start + 1;
            while (true)
            {
                if (i >= pattern.Length)
                {
                    errorMessage = "The brace expression is not complete";
                    return false;
                }

                var c = pattern[i];
                if (c is ',' or '}')
                {
                    FlushLiteral(parts, ref currentLiteral, settings.IgnoreCase);
                    alternatives.Add([.. parts]);
                    parts.Clear();
                    alternativeRanges.Add((alternativeStart, i));
                    i++;
                    if (c == '}')
                        break;

                    alternativeStart = i;
                    continue;
                }

                if (c == '\\')
                {
                    if (i + 1 >= pattern.Length)
                    {
                        errorMessage = "Expecting a character after '\\'";
                        return false;
                    }

                    // An escaped separator still separates two segments
                    if (settings.IsPatternSeparator(pattern[i + 1]))
                    {
                        requiresExpansion = true;
                    }

                    currentLiteral.Append(pattern[i + 1]);
                    i += 2;
                    continue;
                }

                if (settings.IsPatternSeparator(c))
                {
                    requiresExpansion = true;
                    currentLiteral.Append(c);
                    i++;
                    continue;
                }

                switch (c)
                {
                    case '?':
                        FlushLiteral(parts, ref currentLiteral, settings.IgnoreCase);
                        parts.Add(settings.AnyCharacterSegment);
                        i++;
                        break;

                    case '*':
                        var starCount = 1;
                        while (i + starCount < pattern.Length && pattern[i + starCount] == '*')
                        {
                            starCount++;
                        }

                        // '**' is a recursive wildcard when it makes a whole path segment once the braces are expanded
                        if (starCount > 1)
                        {
                            requiresExpansion = true;
                        }

                        FlushLiteral(parts, ref currentLiteral, settings.IgnoreCase);
                        if (parts.Count == 0 || parts[^1] is not MatchAllSubSegment)
                        {
                            parts.Add(MatchAllSubSegment.Instance);
                        }

                        i += starCount;
                        break;

                    case '[' when settings.SupportsBracketExpression:
                        switch (ParseBracketExpression(pattern, i, settings, visitedItems: null, out var bracketExpression, out var bracketExpressionEnd, out errorMessage))
                        {
                            case BracketExpressionParseResult.Parsed:
                                FlushLiteral(parts, ref currentLiteral, settings.IgnoreCase);
                                parts.Add(bracketExpression!);
                                i = bracketExpressionEnd;
                                break;

                            case BracketExpressionParseResult.NotABracketExpression:
                                currentLiteral.Append(c);
                                i++;
                                break;

                            default:
                                Debug.Assert(errorMessage is not null);
                                return false;
                        }

                        break;

                    case '{':
                        if (!TryParseAlternation(pattern, i, nestingDepth + 1, settings, out var nested, out var nestedEnd, out _, out errorMessage))
                            return false;

                        if (nested is null)
                        {
                            requiresExpansion = true;
                        }
                        else
                        {
                            FlushLiteral(parts, ref currentLiteral, settings.IgnoreCase);
                            parts.Add(nested);
                        }

                        i = nestedEnd;
                        break;

                    default:
                        currentLiteral.Append(c);
                        i++;
                        break;
                }
            }

            end = i;
            errorMessage = null;
            if (!requiresExpansion)
            {
                segment = new AlternationSegment([.. alternatives]);
            }

            return true;
        }
        finally
        {
            currentLiteral.Dispose();
        }

        static void FlushLiteral(List<Segment> parts, ref ValueStringBuilder currentLiteral, bool ignoreCase)
        {
            if (currentLiteral.Length > 0)
            {
                parts.Add(new LiteralSegment(currentLiteral.AsSpan().ToString(), ignoreCase));
                currentLiteral.Clear();
            }
        }
    }

    /// <summary>
    ///     Parses the pattern once per alternative of the brace expression between <paramref name="start"/> and
    ///     <paramref name="end"/>, as bash does for a brace expansion, and returns a glob that matches the paths one
    ///     of the patterns matches.
    /// </summary>
    /// <param name="originalPattern">The pattern given to the parser, which <paramref name="pattern"/> is a part of.</param>
    private static bool TryExpandAlternation(ReadOnlySpan<char> originalPattern, ReadOnlySpan<char> pattern, int start, int end, List<(int Start, int End)> alternativeRanges, GlobDialect dialect, GlobOptions options, bool matchGitDirectoryContent, bool exclude, int expansionDepth, ExpandedSegmentCache? segmentCache, [NotNullWhen(true)] out Glob? result, [NotNullWhen(false)] out string? errorMessage)
    {
        result = null;

        // Parsing the patterns costs memory and time, so count them before when the first brace expression is expanded:
        // the braces that come before it do not need an expansion. When the count is unknown, the text that follows is
        // invalid, and parsing the first pattern reports the error.
        var depth = expansionDepth + 1;
        var patternCount = 0;
        if (expansionDepth == 0 && BraceExpansionCounter.TryCount(pattern[start..], out var totalPatternCount, out var totalDepth))
        {
            depth = totalDepth;
            patternCount = totalPatternCount;
            if ((long)patternCount * originalPattern.Length >= MinSharedExpansionLength)
            {
                segmentCache = new ExpandedSegmentCache();
            }
        }

        if (depth > MaxExpansionDepth)
        {
            errorMessage = $"the pattern holds more than {MaxExpansionDepth} brace expressions with a '/' or a '**'";
            return false;
        }

        if (patternCount > MaxExpandedPatternCount)
        {
            errorMessage = $"the brace expressions expand into more than {MaxExpandedPatternCount} patterns";
            return false;
        }

        // The text around the braces comes from the original pattern, which keeps what the parser trimmed before
        // reading the braces, such as a leading '!'. Should the parser read a copy instead, rebuild that '!'.
        string? copiedPattern = null;
        if (!originalPattern.Overlaps(pattern, out var offset))
        {
            copiedPattern = exclude ? string.Concat("!", pattern) : pattern.ToString();
            originalPattern = copiedPattern;
            offset = exclude ? 1 : 0;
        }

        var prefix = originalPattern[..(offset + start)];
        var suffix = originalPattern[(offset + end)..];
        var alternatives = new List<Glob>(alternativeRanges.Count);
        foreach (var (alternativeStart, alternativeEnd) in alternativeRanges)
        {
            var alternative = pattern[alternativeStart..alternativeEnd];

            // A '!' that starts the expanded pattern would negate it
            var escapeExclamationMark = prefix.IsEmpty && alternative is ['!', ..];
            var expanded = string.Concat(prefix, escapeExclamationMark ? "\\" : "", alternative, suffix);
            if (!TryParse(expanded, dialect, options, matchGitDirectoryContent, expansionDepth + 1, segmentCache, out var glob, out errorMessage))
                return false;

            alternatives.Add(glob);
        }

        errorMessage = null;
        result = Glob.CreateUnion(alternatives, copiedPattern ?? originalPattern.ToString(), exclude ? GlobMode.Exclude : GlobMode.Include, dialect);
        return true;
    }

    /// <param name="isAtPatternStart">Whether only separators precede the separator, which makes the pattern an absolute path.</param>
    private static bool TryFinishSegmentAtSeparator(List<Segment> segments, List<bool> matchLeadingDot, ref List<Segment>? subSegments, ref ValueStringBuilder currentLiteral, GlobParserSettings settings, bool currentSegmentMatchLeadingDot, bool isAtPatternStart, [NotNullWhen(false)] out string? errorMessage)
    {
        errorMessage = null;
        if (subSegments is not null || currentLiteral.Length > 0)
        {
            FinishSegment(segments, matchLeadingDot, ref subSegments, ref currentLiteral, settings.IgnoreCase, currentSegmentMatchLeadingDot, settings.PathSeparatorAware, settings.SlashSeparatorOnly);
            return true;
        }

        // The segment before the separator is empty: the pattern starts with a separator, or holds two consecutive ones
        switch (settings.EmptySegmentHandling)
        {
            case EmptySegmentHandling.Match:
                segments.Add(EmptySegment.Instance);
                matchLeadingDot.Add(true);
                break;

            case EmptySegmentHandling.MatchLeading when isAtPatternStart:
                segments.Add(EmptySegment.Instance);
                matchLeadingDot.Add(true);
                break;

            case EmptySegmentHandling.Reject:
                errorMessage = "the pattern contains an empty path segment, which no path can match";
                return false;
        }

        return true;
    }

    private static bool TryApplyParentSegment(List<Segment> segments, List<bool> matchLeadingDot, GlobParserSettings settings, [NotNullWhen(false)] out string? errorMessage)
    {
        errorMessage = null;
        if (settings.Dialect is GlobDialect.MSBuild)
        {
            // MSBuild does not accept a '..' after the first wildcard of a file spec
            if (segments.Exists(segment => segment is not (LiteralSegment or EmptySegment)))
            {
                errorMessage = "the pattern cannot contain '..' after a wildcard";
                return false;
            }

            // MSBuild resolves a leading '..' against the project directory: it cannot be normalized away, so it stays
            // a literal segment that matches a relative path starting with '..'.
            if (segments.Count == 0 || segments[^1] is EmptySegment or LiteralSegment { Value: ".." })
            {
                segments.Add(new LiteralSegment("..", settings.IgnoreCase));
                matchLeadingDot.Add(true);
                return true;
            }
        }
        else
        {
            if (segments.Count == 0)
            {
                errorMessage = "the pattern cannot start with '..'";
                return false;
            }

            if (segments[^1] is RecursiveMatchAllSegment)
            {
                errorMessage = "the pattern cannot contain '..' after a '**'";
                return false;
            }
        }

        segments.RemoveAt(segments.Count - 1);
        matchLeadingDot.RemoveAt(matchLeadingDot.Count - 1);
        return true;
    }

    /// <summary>
    ///     Returns the number of characters of the path separator at <paramref name="index"/>, or 0 when there is none.
    ///     An escaped separator ('\/', or '%2F' for MSBuild) is a separator too, as escaping an ordinary character
    ///     yields the character itself.
    /// </summary>
    private static int GetSeparatorLength(ReadOnlySpan<char> pattern, int index, GlobParserSettings settings)
    {
        if (index >= pattern.Length)
            return 0;

        var c = pattern[index];
        if (settings.IsPatternSeparator(c))
            return 1;

        if (c == '\\' && settings.SupportsEscape && index + 1 < pattern.Length && settings.IsPatternSeparator(pattern[index + 1]))
            return 2;

        if (settings.Dialect is GlobDialect.MSBuild && TryDecodeMsBuildEscape(pattern, index, out var decoded) && settings.IsPatternSeparator(decoded))
            return 3;

        return 0;
    }

    private static bool IsEndOfSegment(ReadOnlySpan<char> pattern, int index, GlobParserSettings settings)
    {
        return index >= pattern.Length || GetSeparatorLength(pattern, index, settings) > 0;
    }

    // canSkipLeadingDotChecks is settings.MatchLeadingDot. The rewrites below collapse a '**' and the segments that
    // follow it into a single segment that jumps to the end of the path, which skips the per-segment
    // CanMatchLeadingDot checks Glob.IsMatchCore would otherwise run - that is why each one records 'true' in
    // matchLeadingDot. They are only sound when leading dots are allowed everywhere. When they are not, only the
    // segments that can reject a path holding a segment that starts with a dot (rejectLeadingDot) are used.
    private static Glob CreateGlob(List<Segment> segments, List<bool> matchLeadingDot, bool exclude, bool ignoreCase, GlobMatchType matchType, bool canSkipLeadingDotChecks, bool pathSeparatorAware, GlobDialect dialect)
    {
        // Optimize segments
        if (canSkipLeadingDotChecks && segments.Count >= 3)
        {
            for (var i = segments.Count - 3; i >= 0; i--)
            {
                if (segments[i] is not RecursiveMatchAllSegment)
                    continue;

                var suffixLength = segments.Count - i - 1;
                if (suffixLength < 2)
                    continue;

                var suffix = new List<string>(suffixLength);
                var isFixedSuffix = true;
                for (var j = 0; j < suffixLength; j++)
                {
                    if (segments[i + j + 1] is LiteralSegment literal)
                    {
                        suffix.Add(literal.Value);
                    }
                    else
                    {
                        isFixedSuffix = false;
                        break;
                    }
                }

                if (isFixedSuffix)
                {
                    segments.RemoveRange(i, suffixLength + 1);
                    matchLeadingDot.RemoveRange(i, suffixLength + 1);
                    segments.Insert(i, new PathSuffixSegment([.. suffix], ignoreCase));
                    matchLeadingDot.Insert(i, true);
                    break;
                }
            }
        }

        if (canSkipLeadingDotChecks && segments.Count >= 2)
        {
            if (segments[^2] is RecursiveMatchAllSegment && segments[^1] is MatchAllSegment) // **/*
            {
                var lastSegment = MatchNonEmptyTextSegment.Instance;
                segments.RemoveRange(segments.Count - 2, 2);
                matchLeadingDot.RemoveRange(matchLeadingDot.Count - 2, 2);
                segments.Add(lastSegment);
                matchLeadingDot.Add(true);
            }
            else if (segments[^2] is RecursiveMatchAllSegment && segments[^1] is EndsWithSegment endsWith && !ContainsPathSeparator(endsWith.Value, dialect)) // **/*.txt
            {
                var lastSegment = new MatchAllEndsWithSegment(endsWith.Value, ignoreCase);
                segments.RemoveRange(segments.Count - 2, 2);
                matchLeadingDot.RemoveRange(matchLeadingDot.Count - 2, 2);
                segments.Add(lastSegment);
                matchLeadingDot.Add(true);
            }
            else if (segments[^2] is RecursiveMatchAllSegment && !segments[^1].IsRecursiveMatchAll) // **/segment
            {
                var lastSegment = new LastSegment(segments[^1]);
                segments.RemoveRange(segments.Count - 2, 2);
                matchLeadingDot.RemoveRange(matchLeadingDot.Count - 2, 2);
                segments.Add(lastSegment);
                matchLeadingDot.Add(true);
            }
        }
        else if (!canSkipLeadingDotChecks && pathSeparatorAware && segments.Count >= 2 && segments[^2] is RecursiveMatchAllSegment && !matchLeadingDot[^2] && !matchLeadingDot[^1])
        {
            // A '**' followed by a segment that matches a single path segment, such as '**/*.cs', matches a path whose
            // last segment matches that segment and none of whose segments start with a dot. The rewritten segment
            // checks the dots itself, instead of trying the segment at every depth. It keeps the 'false' of the '**',
            // which IsPartialMatch reads to skip the directories that start with a dot.
            Segment? lastSegment = segments[^1] switch
            {
                EndsWithSegment endsWith when !ContainsPathSeparator(endsWith.Value, dialect) => new MatchAllEndsWithSegment(endsWith.Value, endsWith.IgnoreCase, rejectLeadingDot: true),
                LiteralSegment or RaggedSegment or StartsWithSegment or ContainsSegment
                    or CharacterSetSegment or CharacterSetInverseSegment or CharacterRangeSegment or CharacterRangeInverseSegment
                    or CharacterRangeIgnoreCaseSegment or CharacterRangeIgnoreCaseInverseSegment or CharacterClassSegment
                    or MatchAnyCharacterSegment or OrSegment => new LastSegment(segments[^1], rejectLeadingDot: true),
                _ => null,
            };

            if (lastSegment is not null)
            {
                segments.RemoveRange(segments.Count - 2, 2);
                matchLeadingDot.RemoveRange(matchLeadingDot.Count - 2, 2);
                segments.Add(lastSegment);
                matchLeadingDot.Add(false);
            }
        }

        return new Glob([.. segments], [.. matchLeadingDot], pathSeparatorAware, exclude ? GlobMode.Exclude : GlobMode.Include, matchType, dialect) { IgnoreCase = ignoreCase };

        // An escaped '\' is an ordinary character of the pattern but a separator of the paths on Windows, so no segment
        // of a path holds it. MatchAllEndsWithSegment compares the end of the whole path, which can hold it.
        static bool ContainsPathSeparator(string value, GlobDialect dialect)
        {
            return !PathReader.UsesSlashSeparatorOnly(dialect) && PathReader.IndexOfSeparator(value) >= 0;
        }
    }

    private static void AppendLiteral(ref ValueStringBuilder currentLiteral, ref bool currentSegmentMatchLeadingDot, List<Segment>? subSegments, char c, bool defaultMatchLeadingDot)
    {
        if (!defaultMatchLeadingDot && c == '.' && subSegments is null && currentLiteral.Length == 0)
        {
            currentSegmentMatchLeadingDot = true;
        }

        currentLiteral.Append(c);
    }

    private static bool TryDecodeMsBuildEscape(ReadOnlySpan<char> pattern, int index, out char c)
    {
        if (pattern[index] == '%' && index + 2 < pattern.Length && TryGetHexValue(pattern[index + 1], out var high) && TryGetHexValue(pattern[index + 2], out var low))
        {
            c = (char)((high * 16) + low);
            return true;
        }

        c = '\0';
        return false;

        static bool TryGetHexValue(char c, out int result)
        {
            if (c is >= '0' and <= '9')
            {
                result = c - '0';
                return true;
            }

            if (c is >= 'a' and <= 'f')
            {
                result = c - 'a' + 10;
                return true;
            }

            if (c is >= 'A' and <= 'F')
            {
                result = c - 'A' + 10;
                return true;
            }

            result = 0;
            return false;
        }
    }

    /// <summary>Parses the bracket expression whose '[' is at <paramref name="start"/>.</summary>
    /// <param name="visitedItems">
    ///     The positions where the items of the previous bracket expressions of the pattern start, or
    ///     <see langword="null"/> when an unterminated bracket expression is invalid. Reading an item from the same
    ///     position gives the same result, so reaching one that did not lead to a ']' tells that this expression is
    ///     unterminated too, without reading the pattern up to its end again.
    /// </param>
    /// <param name="end">The index of the character that follows the closing ']'.</param>
    private static BracketExpressionParseResult ParseBracketExpression(ReadOnlySpan<char> pattern, int start, GlobParserSettings settings, bool[]? visitedItems, out Segment? segment, out int end, out string? errorMessage)
    {
        segment = null;
        end = start;
        errorMessage = null;

        var ranges = new List<CharacterRange>();
        List<NamedCharacterClass>? classes = null;
        List<int>? ordinaryBrackets = null;

        // The position of the ']' found by the last search of the end of a named class (the length of the pattern when there is
        // none): the next searches start after the previous ones, so each part of the pattern is searched once
        var nextClosingBracket = 0;

        var i = start + 1;
        var inverse = i < pattern.Length && (pattern[i] == '!' || (pattern[i] == '^' && settings.SupportsCaretNegation));
        if (inverse)
        {
            i++;
        }

        // A ']' that comes first is an ordinary character: '[]a]' matches ']' or 'a'. Ruby's fnmatch closes the
        // expression on any ']', so '[]' matches nothing and '[!]' matches any character.
        var isFirst = settings.ReadsLeadingClosingBracketAsLiteral;
        while (true)
        {
            if (i >= pattern.Length)
            {
                // POSIX reads a '[' that does not open a complete bracket expression as an ordinary character
                if (settings.ReadsUnterminatedBracketAsLiteral)
                    return BracketExpressionParseResult.NotABracketExpression;

                errorMessage = "The bracket expression is not complete";
                return BracketExpressionParseResult.Invalid;
            }

            var c = pattern[i];
            if (c == ']' && !isFirst)
            {
                i++;
                break;
            }

            // The first item is not recorded, as a ']' is an ordinary character there. The parser continues after an
            // expression that is terminated, so a recorded position always belongs to an unterminated one.
            if (visitedItems is not null && !isFirst)
            {
                if (visitedItems[i])
                    return BracketExpressionParseResult.NotABracketExpression;

                visitedItems[i] = true;
            }

            isFirst = false;

            if (c == '[' && i + 1 < pattern.Length)
            {
                if (pattern[i + 1] == ':' && settings.SupportsNamedCharacterClass)
                {
                    var classResult = TryReadNamedCharacterClass(pattern, i, settings.Dialect, ref nextClosingBracket, out var namedCharacterClass, out var length);
                    if (classResult is BracketExpressionParseResult.Parsed)
                    {
                        // A class cannot start a range, so a '-' that follows it is an ordinary character
                        classes ??= [];
                        classes.Add(namedCharacterClass);
                        i += length;
                        continue;
                    }

                    if (classResult is BracketExpressionParseResult.Invalid)
                    {
                        errorMessage = "The bracket expression contains an unknown character class";
                        return BracketExpressionParseResult.Invalid;
                    }
                }
                else if (pattern[i + 1] == '=' && settings.SupportsEquivalenceClass)
                {
                    // An equivalence class holds a single character in the POSIX locale. As for a class, it cannot
                    // start a range. Anything but "[=c=]" leaves the '[' as an ordinary character.
                    if (i + 4 < pattern.Length && pattern[i + 3] == '=' && pattern[i + 4] == ']')
                    {
                        ranges.Add(new CharacterRange(pattern[i + 2]));
                        i += 5;
                        continue;
                    }

                    // Whether '[=' opens a class can depend on the text that follows the bracket expression: "[[=]"
                    // is the set of '[' and '=', but "[[=]=]" holds the equivalence class of ']'. The '[' is escaped
                    // when the expression is written back, so that it keeps its meaning whatever follows it.
                    ordinaryBrackets ??= [];
                    ordinaryBrackets.Add(i);
                }
            }

            if (!TryReadBracketCharacter(pattern, ref i, settings, out var rangeStart, out errorMessage))
                return BracketExpressionParseResult.Invalid;

            // A '-' that comes last is an ordinary character: '[a-]' matches 'a' or '-'
            if (i + 1 < pattern.Length && pattern[i] == '-' && pattern[i + 1] != ']')
            {
                i++;
                if (!TryReadBracketCharacter(pattern, ref i, settings, out var rangeEnd, out errorMessage))
                    return BracketExpressionParseResult.Invalid;

                if (rangeStart > rangeEnd)
                {
                    switch (settings.ReversedRangeHandling)
                    {
                        case ReversedRangeHandling.Reject:
                            errorMessage = $"Invalid range '{rangeStart}' > '{rangeEnd}'";
                            return BracketExpressionParseResult.Invalid;

                        case ReversedRangeHandling.MatchStart:
                            // wildmatch compares the character before it sees the '-', so it still matches the start
                            ranges.Add(new CharacterRange(rangeStart));
                            break;

                        case ReversedRangeHandling.MatchBounds:
                            // Ruby's fnmatch tests each bound of the range on its own before the interval
                            ranges.Add(new CharacterRange(rangeStart));
                            ranges.Add(new CharacterRange(rangeEnd));
                            break;
                    }

                    // glibc and the BSD libc read a reversed range as a range that contains no character
                    continue;
                }

                ranges.Add(new CharacterRange(rangeStart, rangeEnd));
            }
            else
            {
                ranges.Add(new CharacterRange(rangeStart));
            }
        }

        // The dialects that follow a specification accept a separator in a bracket expression, which simply never
        // matches as a path segment does not contain any separator.
        // Only the separator of the patterns is rejected, so that a pattern is valid on every OS: '[A-z]' holds a '\',
        // which is a separator of the paths on Windows.
        if (settings.RejectsSeparatorInBracketExpression && ranges.Exists(range => range.IsInRange('/')))
        {
            errorMessage = "range contains a path separator";
            return BracketExpressionParseResult.Invalid;
        }

        segment = CreateRangeSubsegment(ranges, classes, inverse, settings.IgnoreCase);
        segment.BracketExpressionText = GetBracketExpressionText(pattern[start..i], start, ordinaryBrackets);
        end = i;
        return BracketExpressionParseResult.Parsed;
    }

    /// <param name="ordinaryBrackets">The indices, in the pattern, of the '[' to escape.</param>
    private static string GetBracketExpressionText(ReadOnlySpan<char> text, int start, List<int>? ordinaryBrackets)
    {
        if (ordinaryBrackets is null)
            return text.ToString();

        var sb = new ValueStringBuilder(stackalloc char[64]);
        var previous = 0;
        foreach (var index in ordinaryBrackets)
        {
            sb.Append(text[previous..(index - start)]);
            sb.Append('\\');
            previous = index - start;
        }

        sb.Append(text[previous..]);
        return sb.ToString();
    }

    /// <summary>Reads a character of a bracket expression that can be a range bound: an ordinary character, an escaped character or a collating symbol.</summary>
    private static bool TryReadBracketCharacter(ReadOnlySpan<char> pattern, ref int index, GlobParserSettings settings, out char value, [NotNullWhen(false)] out string? errorMessage)
    {
        errorMessage = null;
        var c = pattern[index];
        if (c == '\\' && settings.SupportsEscapeInBracketExpression)
        {
            if (index + 1 >= pattern.Length)
            {
                value = default;
                errorMessage = "Expecting a character after '\\'";
                return false;
            }

            value = pattern[index + 1];
            index += 2;
            return true;
        }

        if (c == '[' && settings.SupportsCollatingSymbol && index + 1 < pattern.Length && pattern[index + 1] == '.')
        {
            // A collating symbol, such as "[.-.]". Its content is read as is, without any escape sequence.
            var length = pattern[(index + 2)..].IndexOf(".]", StringComparison.Ordinal);
            if (length != 1)
            {
                value = default;
                errorMessage = length < 0 ? "The collating symbol is not complete" : "Only collating symbols made of a single character are supported";
                return false;
            }

            value = pattern[index + 2];
            index += 5;
            return true;
        }

        value = c;
        index++;
        return true;
    }

    /// <summary>Reads the character class, such as "[:alpha:]", whose '[' is at <paramref name="index"/> and followed by a ':'.</summary>
    /// <param name="nextClosingBracket">The position of the first ']' after the previous class read in the bracket expression, or the length of the pattern when there is none. It is updated when it is before the class.</param>
    /// <returns>
    ///     <see cref="BracketExpressionParseResult.NotABracketExpression"/> when the text is not a class, in which case
    ///     the '[' is an ordinary character, and <see cref="BracketExpressionParseResult.Invalid"/> when it names an
    ///     unknown class, which makes the pattern unable to match anything.
    /// </returns>
    private static BracketExpressionParseResult TryReadNamedCharacterClass(ReadOnlySpan<char> pattern, int index, GlobDialect dialect, ref int nextClosingBracket, out NamedCharacterClass result, out int length)
    {
        result = default;
        length = 0;

        var nameStart = index + 2;
        int nameEnd;
        if (dialect is GlobDialect.Git)
        {
            // wildmatch reads up to the next ']', and only sees a class when that ']' follows a ':'
            if (nextClosingBracket < nameStart)
            {
                var closingBracket = pattern[nameStart..].IndexOf(']');
                nextClosingBracket = closingBracket < 0 ? pattern.Length : nameStart + closingBracket;
            }

            if (nextClosingBracket == nameStart || nextClosingBracket == pattern.Length || pattern[nextClosingBracket - 1] != ':')
                return BracketExpressionParseResult.NotABracketExpression;

            nameEnd = nextClosingBracket - 1;
        }
        else
        {
            // glibc only reads lowercase letters as a class name
            nameEnd = nameStart;
            while (true)
            {
                if (nameEnd + 1 >= pattern.Length)
                    return BracketExpressionParseResult.NotABracketExpression;

                if (pattern[nameEnd] == ':' && pattern[nameEnd + 1] == ']')
                    break;

                if (pattern[nameEnd] is < 'a' or > 'z')
                    return BracketExpressionParseResult.NotABracketExpression;

                nameEnd++;
            }
        }

        switch (pattern[nameStart..nameEnd])
        {
            case "alnum": result = NamedCharacterClass.Alnum; break;
            case "alpha": result = NamedCharacterClass.Alpha; break;
            case "blank": result = NamedCharacterClass.Blank; break;
            case "cntrl": result = NamedCharacterClass.Cntrl; break;
            case "digit": result = NamedCharacterClass.Digit; break;
            case "graph": result = NamedCharacterClass.Graph; break;
            case "lower": result = NamedCharacterClass.Lower; break;
            case "print": result = NamedCharacterClass.Print; break;
            case "punct": result = NamedCharacterClass.Punct; break;
            case "space": result = NamedCharacterClass.Space; break;
            case "upper": result = NamedCharacterClass.Upper; break;
            case "xdigit": result = NamedCharacterClass.XDigit; break;
            default: return BracketExpressionParseResult.Invalid;
        }

        length = nameEnd + 2 - index;
        return BracketExpressionParseResult.Parsed;
    }

    private static Segment CreateRangeSubsegment(List<CharacterRange> ranges, List<NamedCharacterClass>? classes, bool inverse, bool ignoreCase)
    {
        List<char>? singleCharRanges = null;
        List<CharacterRange>? rangeCharRanges = null;
        foreach (var range in ranges)
        {
            if (range.IsSingleCharacterRange)
            {
                singleCharRanges ??= [];
                singleCharRanges.Add(range.Min);
            }
            else
            {
                rangeCharRanges ??= [];
                rangeCharRanges.Add(range);
            }
        }

        if (classes is null)
        {
            if (singleCharRanges is not null)
            {
                if (rangeCharRanges is null)
                    return CreateCharacterSet([.. singleCharRanges], inverse, ignoreCase);
            }
            else if (rangeCharRanges is not null && rangeCharRanges.Count == 1)
            {
                return CreateCharacterRange(rangeCharRanges[0], ignoreCase, inverse);
            }
        }
        else if (!inverse && singleCharRanges is null && rangeCharRanges is null && classes.Count == 1)
        {
            return new CharacterClassSegment(classes[0], ignoreCase);
        }

        // Inverse flags is set on the combination
        var segments = new List<Segment>(
            (rangeCharRanges?.Count ?? 0) + (singleCharRanges is null ? 0 : 1) + (classes?.Count ?? 0));
        if (singleCharRanges is not null)
        {
            segments.Add(CreateCharacterSet([.. singleCharRanges], inverse: false, ignoreCase));
        }

        if (rangeCharRanges is not null)
        {
            foreach (var range in rangeCharRanges)
            {
                segments.Add(CreateCharacterRange(range, ignoreCase, inverse: false));
            }
        }

        if (classes is not null)
        {
            foreach (var characterClass in classes)
            {
                segments.Add(new CharacterClassSegment(characterClass, ignoreCase));
            }
        }

        return new OrSegment([.. segments], inverse);
    }

    private static Segment CreateCharacterSet(char[] set, bool inverse, bool ignoreCase)
    {
        return inverse ? new CharacterSetInverseSegment(new string(set), ignoreCase) : new CharacterSetSegment(new string(set), ignoreCase);
    }

    private static Segment CreateCharacterRange(CharacterRange range, bool ignoreCase, bool inverse)
    {
        return (ignoreCase, inverse) switch
        {
            (ignoreCase: false, inverse: false) => new CharacterRangeSegment(range),
            (ignoreCase: false, inverse: true) => new CharacterRangeInverseSegment(range),
            (ignoreCase: true, inverse: false) => new CharacterRangeIgnoreCaseSegment(range),
            (ignoreCase: true, inverse: true) => new CharacterRangeIgnoreCaseInverseSegment(range),
        };
    }

    /// <param name="restrictsLeadingDot">Whether a leading dot of the path segment must be written in the pattern instead of being matched by a wildcard or a bracket expression.</param>
    /// <param name="requiresLiteralLeadingDot">Whether the segment itself must check that a leading dot is written in the pattern, as it depends on the alternative of an alternation.</param>
    private static Segment CreateSegment(List<Segment> parts, bool ignoreCase, bool pathSeparatorAware, bool slashSeparatorOnly, bool restrictsLeadingDot, bool requiresLiteralLeadingDot)
    {
        Debug.Assert(parts.Count > 0);
        Debug.Assert(!requiresLiteralLeadingDot || parts[0] is AlternationSegment);

        MergeLiterals(parts, ignoreCase, pathSeparatorAware, slashSeparatorOnly, restrictsLeadingDot);

        // Try to optimize common cases
        if (parts.Count == 2)
        {
            // Starts with: test.*
            if (parts[1] is MatchAllSubSegment && parts[0] is LiteralSegment startsWithLiteral)
                return new StartsWithSegment(startsWithLiteral.Value, ignoreCase);
        }

        if (parts.Count > 2)
        {
            if (parts.Count > 2 && parts[^1] is MatchAllSubSegment && parts[^3] is MatchAllSubSegment && parts[^2] is LiteralSegment containsLiteral) // Contains: *test*
            {
                parts.RemoveRange(parts.Count - 3, 3);
                parts.Add(new ContainsSegment(containsLiteral.Value, ignoreCase));
            }
        }

        if (parts.Count >= 2)
        {
            if (parts[^2] is MatchAllSubSegment && parts[^1] is LiteralSegment endsWithLiteral) // Ends with: *.txt
            {
                parts.RemoveRange(parts.Count - 2, 2);
                parts.Add(new EndsWithSegment(endsWithLiteral.Value, ignoreCase));
            }

            // *(pattern) => Check if the first character is known and easily validatable
            // /, \, Literal[0], CharacterSet [abc], CharacterRange [a-z] if interval is small (<=5), Alternation {abc,def}
            // An insertion moves the next parts: when there are many of them, the parts are copied to another list instead
            const int MaxPartsForInsertion = 64;
            List<Segment>? result = null;
            for (var i = 0; i < parts.Count - 1; i++)
            {
                if (parts[i] is MatchAllSubSegment)
                {
                    var next = parts[i + 1];
                    List<char>? nextCharacters = null;
                    switch (next)
                    {
                        case LiteralSegment literal when literal.Value.Length > 0:
                            nextCharacters = [literal.Value[0]];
                            break;

                        case CharacterSetSegment characterSet:
                            nextCharacters = [];
                            foreach (var character in characterSet.Set)
                            {
                                nextCharacters.Add(character);
                            }

                            break;

                        case CharacterRangeSegment characterRange when characterRange.Range.Length < 3:
                            nextCharacters = [.. characterRange.Range.EnumerateCharacters()];
                            break;

                        case AlternationSegment alternation:
                            // An alternative that can start with any character, or consume nothing, makes the next
                            // character unknown.
                            var alternationCharacters = RaggedSegment.GetLeadingCharacters([alternation]);
                            if (alternationCharacters is not null)
                            {
                                nextCharacters = [.. alternationCharacters];
                            }

                            break;
                    }

                    // The segment skips ahead to the next character the following subsegment could match, so it is
                    // only sound when every one of those characters is known.
                    if (nextCharacters is not null && IgnoreCaseExpansion.TryExpand(CollectionsMarshal.AsSpan(nextCharacters), ignoreCase, out var expandedCharacters))
                    {
                        var stopCharacters = new List<char>(expandedCharacters);
                        if (pathSeparatorAware && slashSeparatorOnly)
                        {
                            stopCharacters.Add('/');
                        }
                        else if (pathSeparatorAware)
                        {
                            stopCharacters.Add(Path.DirectorySeparatorChar);
                            if (Path.DirectorySeparatorChar != Path.AltDirectorySeparatorChar)
                            {
                                stopCharacters.Add(Path.AltDirectorySeparatorChar);
                            }
                        }

                        var consumeSegment = new ConsumeSegmentUntilSegment([.. stopCharacters]);
                        if (result is null && parts.Count < MaxPartsForInsertion)
                        {
                            parts.Insert(i, consumeSegment);
                            i++;
                        }
                        else
                        {
                            if (result is null)
                            {
                                result = new List<Segment>(parts.Count * 2);
                                result.AddRange(CollectionsMarshal.AsSpan(parts)[..i]);
                            }

                            result.Add(consumeSegment);
                        }
                    }
                }

                result?.Add(parts[i]);
            }

            if (result is not null)
            {
                result.Add(parts[^1]);
                parts = result;
            }
        }

        if (parts[^1] is MatchAllSubSegment)
        {
            parts[^1] = MatchAllEndOfSegment.Instance;
        }

        // An alternation is a branch point that only the matcher in RaggedSegment can resolve, so it never becomes a
        // standalone segment.
        if (parts.Count == 1 && parts[0] is not AlternationSegment)
            return parts[0];

        return new RaggedSegment(parts.ToArray(), requiresLiteralLeadingDot);
    }

    /// <summary>Replaces the consecutive literals and single character sets with one literal, such as "abc[d]".</summary>
    private static void MergeLiterals(List<Segment> parts, bool ignoreCase, bool pathSeparatorAware, bool slashSeparatorOnly, bool restrictsLeadingDot)
    {
        // Most segments have nothing to merge
        var index = 0;
        while (index < parts.Count - 1 && (GetString(parts[index + 1]) is null || GetString(parts[index]) is null))
        {
            index++;
        }

        if (index >= parts.Count - 1)
            return;

        var count = index;
        while (index < parts.Count)
        {
            var end = index;
            while (end < parts.Count && GetString(parts[end]) is not null)
            {
                end++;
            }

            if (end - index > 1)
            {
                var sb = new StringBuilder();
                for (; index < end; index++)
                {
                    sb.Append(GetString(parts[index]));
                }

                parts[count] = new LiteralSegment(sb.ToString(), ignoreCase);
            }
            else
            {
                parts[count] = parts[index];
                index++;
            }

            count++;
        }

        parts.RemoveRange(count, parts.Count - count);

        // A path segment never contains a separator, so '[/]' never matches, whereas a literal holding a
        // separator would read past the end of the segment. A '[.]' must not become a literal either when the
        // leading dot has to be written in the pattern: '{,.a}[.]a' does not match '.a', and the pattern that
        // ToString writes for '[.]a' must not become '.a'.
        string? GetString(Segment segment)
        {
            return segment switch
            {
                LiteralSegment literal => literal.Value,
                CharacterSetSegment set when set.Set.Length == 1 && !(pathSeparatorAware && (slashSeparatorOnly ? set.Set[0] is '/' : PathReader.IsPathSeparator(set.Set[0]))) && !(restrictsLeadingDot && set.Set[0] == '.') => set.Set,
                _ => null,
            };
        }
    }

    private enum BracketExpressionParseResult
    {
        Parsed,
        NotABracketExpression,
        Invalid,
    }

    /// <summary>How a bracket expression reads a range whose start comes after its end, such as "[z-a]".</summary>
    private enum ReversedRangeHandling
    {
        /// <summary>The pattern is invalid.</summary>
        Reject,

        /// <summary>The range contains no character.</summary>
        Empty,

        /// <summary>The range only contains its start.</summary>
        MatchStart,

        /// <summary>The range only contains its start and its end.</summary>
        MatchBounds,
    }

    /// <summary>How a pattern reads an empty path segment, which comes before a leading separator or between two consecutive ones.</summary>
    private enum EmptySegmentHandling
    {
        /// <summary>The separators are collapsed.</summary>
        Ignore,

        /// <summary>The segment only matches an empty path segment.</summary>
        Match,

        /// <summary>A leading separator makes the pattern absolute, and the other separators are collapsed.</summary>
        MatchLeading,

        /// <summary>No path can match the pattern.</summary>
        Reject,
    }

    private readonly struct GlobParserSettings
    {
        public GlobParserSettings(GlobDialect dialect, GlobOptions options)
        {
            Dialect = dialect;
            IgnoreCase = options.HasFlag(GlobOptions.IgnoreCase);

            // Only the Standard dialect hides the entries whose name starts with a dot: fnmatch without FNM_PERIOD,
            // gitignore and MSBuild all match them with a wildcard.
            MatchLeadingDot = dialect is not GlobDialect.Standard || options.HasFlag(GlobOptions.MatchLeadingDot);
        }

        public GlobDialect Dialect { get; }
        public bool IgnoreCase { get; }
        public bool MatchLeadingDot { get; }

        private bool IsPosix => Dialect is GlobDialect.Posix or GlobDialect.PosixPath;

        // fnmatch and gitignore read '.' and '..' as ordinary names
        public bool NormalizeDotSegments => Dialect is GlobDialect.Standard or GlobDialect.MSBuild;
        public bool PathSeparatorAware => Dialect is not GlobDialect.Posix;
        public bool SlashSeparatorOnly => PathReader.UsesSlashSeparatorOnly(Dialect);
        public bool SupportsLeadingExclude => Dialect is GlobDialect.Standard or GlobDialect.Git;

        // MSBuild escapes a character with '%XX', and '\' is a path separator
        public bool SupportsEscape => Dialect is not GlobDialect.MSBuild;

        // git treats '{' and '}' as ordinary characters.
        public bool SupportsBraceExpression => Dialect is GlobDialect.Standard;
        public bool SupportsRecursiveWildcard => Dialect is GlobDialect.Standard or GlobDialect.Git or GlobDialect.MSBuild or GlobDialect.GitHubCodeOwners or GlobDialect.GitLabCodeOwners;

        // gitignore reads any run of '*' that makes a whole path segment as '**'
        public bool ReadsStarRunAsRecursiveWildcard => Dialect is GlobDialect.Git or GlobDialect.GitHubCodeOwners;

        public EmptySegmentHandling EmptySegmentHandling => Dialect switch
        {
            GlobDialect.PosixPath => EmptySegmentHandling.Match,
            GlobDialect.MSBuild => EmptySegmentHandling.MatchLeading,
            GlobDialect.Git or GlobDialect.GitHubCodeOwners => EmptySegmentHandling.Reject,
            GlobDialect.GitLabCodeOwners => EmptySegmentHandling.Match,
            GlobDialect.Standard => EmptySegmentHandling.MatchLeading,
            _ => EmptySegmentHandling.Ignore,
        };

        // GitHub CODEOWNERS files do not support character ranges
        public bool SupportsBracketExpression => Dialect is not (GlobDialect.MSBuild or GlobDialect.GitHubCodeOwners);
        public bool SupportsCaretNegation => Dialect is not GlobDialect.Standard;
        public bool SupportsEscapeInBracketExpression => Dialect is not GlobDialect.Standard;
        // Ruby's fnmatch has no character classes
        public bool SupportsNamedCharacterClass => Dialect is not (GlobDialect.Standard or GlobDialect.GitLabCodeOwners);
        public bool SupportsEquivalenceClass => IsPosix;
        public bool SupportsCollatingSymbol => IsPosix;
        public bool ReadsUnterminatedBracketAsLiteral => IsPosix;
        public bool ReadsLeadingClosingBracketAsLiteral => Dialect is not GlobDialect.GitLabCodeOwners;
        public ReversedRangeHandling ReversedRangeHandling => Dialect switch
        {
            GlobDialect.Standard => ReversedRangeHandling.Reject,
            GlobDialect.Git => ReversedRangeHandling.MatchStart,
            GlobDialect.GitLabCodeOwners => ReversedRangeHandling.MatchBounds,
            _ => ReversedRangeHandling.Empty,
        };

        public bool RejectsSeparatorInBracketExpression => Dialect is GlobDialect.Standard;

        public Segment AnyCharacterSegment => Dialect is GlobDialect.Posix ? MatchAnyTextCharacterSegment.Instance : MatchAnyCharacterSegment.Instance;

        public bool IsPatternSeparator(char c)
        {
            return Dialect switch
            {
                GlobDialect.Posix => false,
                GlobDialect.MSBuild => c is '/' or '\\',
                _ => c == '/',
            };
        }
    }
}
