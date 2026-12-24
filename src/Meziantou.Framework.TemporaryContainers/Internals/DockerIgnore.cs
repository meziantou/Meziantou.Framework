using System.Text;
using System.Text.RegularExpressions;

namespace Meziantou.Framework.TemporaryContainers.Internals;

/// <summary>The rules of a <c>.dockerignore</c> file, applied the way the docker CLI applies them to a build context.</summary>
/// <remarks>
/// A pattern is anchored at the root of the context and matched with the rules of moby's <c>patternmatcher</c>: the ones of
/// Go's <c>filepath.Match</c>, plus <c>**</c>, which matches any number of directories. A pattern that starts with <c>!</c>
/// is an exception, and the last pattern that matches a path decides. A path is excluded when it, or one of its parent
/// directories, is excluded.
/// </remarks>
internal sealed class DockerIgnore
{
    private readonly Pattern[] _patterns;

    private DockerIgnore(Pattern[] patterns, bool hasExceptions)
    {
        _patterns = patterns;
        HasExceptions = hasExceptions;
    }

    /// <summary>Whether an exception can bring back a path below an excluded directory: one of the ignore file, or a path that is never excluded and is not at the root of the context.</summary>
    public bool HasExceptions { get; }

    /// <summary>Parses the content of a <c>.dockerignore</c> file.</summary>
    /// <param name="content">The content of the file.</param>
    /// <param name="alwaysIncludedPaths">The paths, relative to the context, that are never excluded. The docker CLI always sends the Dockerfile and the ignore file.</param>
    /// <exception cref="ContainerRuntimeException">A pattern is not valid. Docker refuses the build too: ignoring the pattern would send what it was meant to exclude.</exception>
    public static DockerIgnore Parse(string content, IEnumerable<string> alwaysIncludedPaths)
    {
        var patterns = new List<Pattern>();
        using var reader = new StringReader(content);
        var isFirstLine = true;
        while (reader.ReadLine() is { } line)
        {
            if (isFirstLine)
            {
                line = line.TrimStart('\uFEFF');
                isFirstLine = false;
            }

            // A comment is only recognized at the very beginning of the line, before the whitespace is trimmed.
            if (line.StartsWith('#', StringComparison.Ordinal))
                continue;

            var rule = line.Trim();
            var text = rule;
            var isException = false;
            if (text.StartsWith('!', StringComparison.Ordinal))
            {
                isException = true;
                text = text[1..].Trim();
                if (text.Length is 0)
                    throw CreateInvalidPatternException(rule);
            }

            text = Clean(text);
            if (text.Length is 0)
                continue;

            patterns.Add(Pattern.TryCreate(text, isException) ?? throw CreateInvalidPatternException(rule));
        }

        var hasExceptions = patterns.Exists(static pattern => pattern.IsException);
        foreach (var path in alwaysIncludedPaths)
        {
            var normalized = Clean(path);
            if (normalized.Length > 0)
            {
                patterns.Add(Pattern.CreateLiteral(normalized, isException: true));
                hasExceptions |= normalized.Contains('/', StringComparison.Ordinal);
            }
        }

        return new DockerIgnore([.. patterns], hasExceptions);
    }

    private static ContainerRuntimeException CreateInvalidPatternException(string rule)
        => new($"The pattern '{rule}' of the .dockerignore file is not valid.");

    /// <summary>Loads the ignore file a build uses: <c>&lt;Dockerfile&gt;.dockerignore</c> next to the Dockerfile when it exists, <c>.dockerignore</c> at the root of the context otherwise.</summary>
    /// <param name="contextDirectory">The build context directory.</param>
    /// <param name="dockerfilePath">The full path of the Dockerfile.</param>
    /// <param name="dockerfileEntryName">The name of the Dockerfile in the context, which is never excluded.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The rules, or <see langword="null"/> when there is no ignore file.</returns>
    public static async Task<DockerIgnore?> LoadAsync(string contextDirectory, string dockerfilePath, string dockerfileEntryName, CancellationToken cancellationToken)
    {
        var dockerfileIgnorePath = dockerfilePath + ".dockerignore";
        var contextIgnorePath = Path.Combine(contextDirectory, ".dockerignore");
        var path = File.Exists(dockerfileIgnorePath) ? dockerfileIgnorePath : contextIgnorePath;
        if (!File.Exists(path))
            return null;

        var content = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        List<string> alwaysIncluded = [dockerfileEntryName, ".dockerignore"];
        var ignoreEntryName = Path.GetRelativePath(contextDirectory, path).Replace('\\', '/');
        if (!ignoreEntryName.StartsWith("../", StringComparison.Ordinal) && !Path.IsPathRooted(ignoreEntryName))
            alwaysIncluded.Add(ignoreEntryName);

        return Parse(content, alwaysIncluded);
    }

    /// <summary>Determines whether a path of the context is excluded.</summary>
    /// <param name="relativePath">The path, relative to the context, with <c>/</c> as the separator.</param>
    public bool IsExcluded(string relativePath)
    {
        bool[]? parentMatches = null;
        for (var index = relativePath.IndexOf('/', StringComparison.Ordinal); index > 0; index = relativePath.IndexOf('/', index + 1, StringComparison.Ordinal))
            _ = IsDirectoryExcluded(relativePath[..index], parentMatches, out parentMatches);

        return IsExcluded(relativePath, parentMatches);
    }

    /// <summary>Determines whether a path of the context is excluded, from the patterns that match its parent directory.</summary>
    /// <param name="relativePath">The path, relative to the context, with <c>/</c> as the separator.</param>
    /// <param name="parentMatches">The matches <see cref="IsDirectoryExcluded"/> gives for the parent directory, or <see langword="null"/> at the root of the context.</param>
    public bool IsExcluded(string relativePath, bool[]? parentMatches) => IsExcluded(relativePath, parentMatches, matches: null);

    /// <summary>Determines whether a directory of the context is excluded, and gets the matches its content is evaluated with.</summary>
    /// <param name="relativePath">The path, relative to the context, with <c>/</c> as the separator.</param>
    /// <param name="parentMatches">The matches of the parent directory, or <see langword="null"/> at the root of the context.</param>
    /// <param name="matches">For each pattern, whether it matches the directory or one of its parents.</param>
    public bool IsDirectoryExcluded(string relativePath, bool[]? parentMatches, out bool[] matches)
    {
        matches = new bool[_patterns.Length];
        return IsExcluded(relativePath, parentMatches, matches);
    }

    private bool IsExcluded(string relativePath, bool[]? parentMatches, bool[]? matches)
    {
        // Same algorithm as moby's PatternMatcher.MatchesUsingParentResults: every pattern is tried in order, so the last
        // one that matches the path or one of its parents wins.
        var excluded = false;
        for (var i = 0; i < _patterns.Length; i++)
        {
            var pattern = _patterns[i];
            var isMatch = parentMatches is not null && parentMatches[i];
            if (!isMatch)
            {
                // An exception cannot change a path that is not excluded, nor a pattern a path that already is. As in
                // moby, a pattern that is skipped counts as not matching for the content of the directory.
                if (pattern.IsException != excluded)
                    continue;

                isMatch = pattern.IsMatch(relativePath);
            }

            if (isMatch)
            {
                excluded = !pattern.IsException;
                if (matches is not null)
                    matches[i] = true;
            }
        }

        return excluded;
    }

    /// <summary>Determines whether an exception could bring back a path below an excluded directory, in which case the directory must still be walked.</summary>
    /// <param name="relativeDirectoryPath">The directory, relative to the context, with <c>/</c> as the separator.</param>
    public bool CanIncludeBelow(string relativeDirectoryPath)
    {
        var directorySegments = relativeDirectoryPath.Split('/');
        foreach (var pattern in _patterns)
        {
            if (pattern.IsException && pattern.CanMatchBelow(directorySegments))
                return true;
        }

        return false;
    }

    /// <summary>Normalizes a pattern like Go's <c>filepath.Clean</c> does, and removes the leading <c>/</c>: the patterns are relative to the context.</summary>
    internal static string Clean(string pattern)
    {
        if (OperatingSystem.IsWindows())
            pattern = pattern.Replace('\\', '/');

        if (pattern.Length is 0)
            return "";

        var isRooted = pattern[0] is '/';
        var segments = new List<string>();
        foreach (var segment in pattern.Split('/'))
        {
            switch (segment)
            {
                case "" or ".":
                    break;

                case ".." when segments.Count > 0 && segments[^1] is not "..":
                    segments.RemoveAt(segments.Count - 1);
                    break;

                // Nothing is above the root
                case ".." when isRooted:
                    break;

                default:
                    segments.Add(segment);
                    break;
            }
        }

        return string.Join('/', segments);
    }

    private enum MatchType
    {
        /// <summary>The path is the text.</summary>
        Exact,

        /// <summary>The path starts with the text: <c>text**</c>.</summary>
        Prefix,

        /// <summary>The path ends with the text: <c>**text</c>. When the text starts with a slash, it can also be the whole path.</summary>
        Suffix,

        /// <summary>The path matches the regular expression.</summary>
        Regex,
    }

    private sealed class Pattern
    {
        private readonly MatchType _matchType;
        private readonly string _text;
        private readonly Regex? _regex;
        private readonly string[] _literalPrefix;
        private readonly bool _isLiteral;

        private Pattern(MatchType matchType, string text, Regex? regex, string[] literalPrefix, bool isLiteral, bool isException)
        {
            _matchType = matchType;
            _text = text;
            _regex = regex;
            _literalPrefix = literalPrefix;
            _isLiteral = isLiteral;
            IsException = isException;
        }

        public bool IsException { get; }

        /// <summary>Creates a pattern that matches a path, whatever the characters of the path.</summary>
        public static Pattern CreateLiteral(string path, bool isException)
            => new(MatchType.Exact, path, regex: null, path.Split('/'), isLiteral: true, isException);

        /// <summary>Creates a pattern, or returns <see langword="null"/> when docker refuses it.</summary>
        public static Pattern? TryCreate(string text, bool isException)
        {
            if (!TryConvertToRegex(text, out var expression))
                return null;

            // The segments before the first wildcard, which a path must start with to be matched.
            var prefix = new List<string>();
            var isLiteral = true;
            foreach (var segment in text.Split('/'))
            {
                if (segment.AsSpan().IndexOfAny("*?[\\") >= 0)
                {
                    isLiteral = false;
                    break;
                }

                prefix.Add(segment);
            }

            var (matchType, matchText) = GetMatchType(text);

            // Like the ones of Go, the expressions must not backtrack: '*a*a*a*b' would take a very long time on some names.
            var regex = matchType is MatchType.Regex ? new Regex(expression, RegexOptions.CultureInvariant | RegexOptions.Singleline | RegexOptions.NonBacktracking, Regex.InfiniteMatchTimeout) : null;
            return new Pattern(matchType, matchText, regex, [.. prefix], isLiteral, isException);
        }

        public bool IsMatch(string path) => _matchType switch
        {
            MatchType.Exact => string.Equals(path, _text, StringComparison.Ordinal),
            MatchType.Prefix => path.StartsWith(_text, StringComparison.Ordinal),
            MatchType.Suffix => path.EndsWith(_text, StringComparison.Ordinal) || (_text.StartsWith('/', StringComparison.Ordinal) && path.AsSpan().SequenceEqual(_text.AsSpan(1))),
            _ => _regex!.IsMatch(path),
        };

        public bool CanMatchBelow(string[] directorySegments)
        {
            // A literal pattern names a single path: it is below the directory only when it is longer.
            if (_isLiteral && _literalPrefix.Length <= directorySegments.Length)
                return false;

            var length = Math.Min(_literalPrefix.Length, directorySegments.Length);
            for (var i = 0; i < length; i++)
            {
                if (!string.Equals(_literalPrefix[i], directorySegments[i], StringComparison.Ordinal))
                    return false;
            }

            return true;
        }

        /// <summary>Gets how a pattern is matched. Most patterns do not need a regular expression.</summary>
        private static (MatchType Type, string Text) GetMatchType(string pattern)
        {
            const string SpecialCharacters = "*?[]\\";

            if (pattern.AsSpan().IndexOfAny(SpecialCharacters) < 0)
                return (MatchType.Exact, pattern);

            // '**text' matches any path that ends with the text, even in the middle of a name: '**.pem' matches
            // 'certs/server.pem'. This is what moby does, and it is not what '**' means at another place of a pattern.
            if (pattern.StartsWith("**", StringComparison.Ordinal) && pattern.AsSpan(2).IndexOfAny(SpecialCharacters) < 0)
                return (MatchType.Suffix, pattern[2..]);

            // '**/*.ext' matches the names that end with '.ext' in any directory
            if (pattern.StartsWith("**/*", StringComparison.Ordinal) && pattern.Length > 4 && pattern.AsSpan(4).IndexOfAny(SpecialCharacters) < 0 && pattern[4] is not '/')
                return (MatchType.Suffix, pattern[4..]);

            if (pattern.EndsWith("**", StringComparison.Ordinal) && pattern.AsSpan(0, pattern.Length - 2).IndexOfAny(SpecialCharacters) < 0)
                return (MatchType.Prefix, pattern[..^2]);

            return (MatchType.Regex, pattern);
        }

        /// <summary>Translates a pattern to a regular expression the way moby's patternmatcher does. Returns <see langword="false"/> when the syntax of the pattern is not valid.</summary>
        private static bool TryConvertToRegex(string pattern, out string expression)
        {
            expression = "";
            var builder = new StringBuilder("^");
            for (var i = 0; i < pattern.Length; i++)
            {
                var c = pattern[i];
                switch (c)
                {
                    case '*' when i + 1 < pattern.Length && pattern[i + 1] == '*':
                        i++;

                        // '**/' matches zero or more directories, a trailing '**' matches everything.
                        if (i + 1 < pattern.Length && pattern[i + 1] == '/')
                            i++;

                        builder.Append(i + 1 >= pattern.Length ? ".*" : "(?:.*/)?");
                        break;

                    case '*':
                        builder.Append("[^/]*");
                        break;

                    case '?':
                        // A character outside of the basic plane is a single character for docker
                        builder.Append("(?:[\\uD800-\\uDBFF][\\uDC00-\\uDFFF]|[^/])");
                        break;

                    case '\\':
                        i++;
                        if (i >= pattern.Length)
                            return false;

                        AppendLiteral(builder, pattern[i]);
                        break;

                    case '[':
                        if (!TryAppendCharacterClass(builder, pattern, ref i))
                            return false;

                        break;

                    default:
                        AppendLiteral(builder, c);
                        break;
                }
            }

            builder.Append('$');
            expression = builder.ToString();
            return true;
        }

        private static void AppendLiteral(StringBuilder builder, char c) => builder.Append(Regex.Escape(c.ToString()));

        /// <summary>Translates a class with the syntax of Go's <c>filepath.Match</c>. On return, <paramref name="index"/> is the position of the closing bracket. As in moby, a class can match a path separator.</summary>
        private static bool TryAppendCharacterClass(StringBuilder builder, string pattern, ref int index)
        {
            index++;
            builder.Append('[');
            if (index < pattern.Length && pattern[index] is '^')
            {
                builder.Append('^');
                index++;
            }

            for (var isFirst = true; ; isFirst = false)
            {
                if (index < pattern.Length && pattern[index] is ']' && !isFirst)
                {
                    builder.Append(']');
                    return true;
                }

                if (!TryReadClassCharacter(pattern, ref index, out var low))
                    return false;

                AppendClassCharacter(builder, low);
                if (index < pattern.Length && pattern[index] is '-')
                {
                    index++;
                    if (!TryReadClassCharacter(pattern, ref index, out var high) || high < low)
                        return false;

                    builder.Append('-');
                    AppendClassCharacter(builder, high);
                }
            }
        }

        private static bool TryReadClassCharacter(string pattern, ref int index, out char c)
        {
            c = default;
            if (index >= pattern.Length || pattern[index] is '-' or ']')
                return false;

            if (pattern[index] is '\\')
            {
                index++;
                if (index >= pattern.Length)
                    return false;
            }

            c = pattern[index];
            index++;

            // The class must be closed
            return index < pattern.Length;
        }

        private static void AppendClassCharacter(StringBuilder builder, char c)
        {
            if (c is '\\' or '[' or ']' or '^' or '-')
                builder.Append('\\');

            builder.Append(c);
        }
    }
}
