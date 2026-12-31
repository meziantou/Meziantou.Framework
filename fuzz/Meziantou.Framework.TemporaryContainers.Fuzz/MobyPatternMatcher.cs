using System.Text;
using System.Text.RegularExpressions;

namespace Meziantou.Framework.TemporaryContainers.Fuzz;

/// <summary>
/// A direct port of the code the docker CLI matches a <c>.dockerignore</c> file with: <c>ignorefile.ReadAll</c> and
/// <c>patternmatcher.MatchesUsingParentResults</c> of <c>github.com/moby/patternmatcher</c>, and the validation of Go's
/// <c>path.Match</c>. It favors the likeness to the original over speed.
/// </summary>
internal sealed class MobyPatternMatcher
{
    private readonly List<Pattern> _patterns = [];

    /// <summary>Reads the file, or returns <see langword="null"/> when docker refuses it.</summary>
    public static MobyPatternMatcher? TryCreate(string content)
    {
        var result = new MobyPatternMatcher();
        var lines = content.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var pattern = lines[i];
            if (i is 0 && pattern.StartsWith('\uFEFF', StringComparison.Ordinal))
                pattern = pattern[1..];

            if (pattern.StartsWith('#', StringComparison.Ordinal))
                continue;

            pattern = pattern.Trim();
            if (pattern.Length is 0)
                continue;

            var invert = pattern[0] is '!';
            if (invert)
                pattern = pattern[1..].Trim();

            if (pattern.Length > 0)
            {
                // Go's filepath.Clean and filepath.ToSlash: a backslash is a separator on Windows, not an escape character
                if (OperatingSystem.IsWindows())
                    pattern = pattern.Replace('\\', '/');

                pattern = Clean(pattern);
                if (pattern.Length > 1 && pattern[0] is '/')
                    pattern = pattern[1..];
            }

            if (invert && pattern.Length is 0)
                return null;

            if (!IsValid(pattern))
                return null;

            try
            {
                result._patterns.Add(new Pattern(pattern, invert));
            }
            catch (RegexParseException)
            {
                return null;
            }
        }

        return result;
    }

    public bool IsExcluded(string path)
    {
        // BuildKit walks the context from its root, and gives the results of a directory to the evaluation of its content
        var segments = path.Split('/');
        var matched = false;
        bool[]? parentMatched = null;
        for (var i = 1; i <= segments.Length; i++)
            matched = MatchesUsingParentResults(string.Join('/', segments[..i]), ref parentMatched);

        return matched;
    }

    private bool MatchesUsingParentResults(string path, ref bool[]? parentMatched)
    {
        var matched = false;
        var result = new bool[_patterns.Count];
        for (var i = 0; i < _patterns.Count; i++)
        {
            var pattern = _patterns[i];
            var match = parentMatched is not null && parentMatched[i];
            if (!match)
            {
                if (pattern.IsExclusion != matched)
                    continue;

                match = pattern.IsMatch(path);
            }

            result[i] = match;
            if (match)
                matched = !pattern.IsExclusion;
        }

        parentMatched = result;
        return matched;
    }

    /// <summary>Go's <c>path.Clean</c>.</summary>
    private static string Clean(string path)
    {
        var rooted = path[0] is '/';
        var output = new List<string>();
        foreach (var element in path.Split('/'))
        {
            if (element is "" or ".")
                continue;

            if (element is not "..")
                output.Add(element);
            else if (output.Count > 0 && output[^1] is not "..")
                output.RemoveAt(output.Count - 1);
            else if (!rooted)
                output.Add(element);
        }

        var result = string.Join('/', output);
        return rooted ? "/" + result : result.Length is 0 ? "." : result;
    }

    /// <summary>The syntax check of Go's <c>path.Match</c>.</summary>
    private static bool IsValid(string pattern)
    {
        for (var i = 0; i < pattern.Length; i++)
        {
            if (pattern[i] is '\\')
            {
                if (++i >= pattern.Length)
                    return false;
            }
            else if (pattern[i] is '[')
            {
                i++;
                if (i < pattern.Length && pattern[i] is '^')
                    i++;

                for (var ranges = 0; ; ranges++)
                {
                    if (i < pattern.Length && pattern[i] is ']' && ranges > 0)
                        break;

                    if (!ReadClassCharacter(ref i))
                        return false;

                    if (pattern[i] is '-')
                    {
                        i++;
                        if (!ReadClassCharacter(ref i))
                            return false;
                    }
                }
            }
        }

        return true;

        bool ReadClassCharacter(ref int i)
        {
            if (i >= pattern.Length || pattern[i] is '-' or ']')
                return false;

            if (pattern[i] is '\\' && ++i >= pattern.Length)
                return false;

            i++;
            return i < pattern.Length;
        }
    }

    private sealed class Pattern
    {
        private readonly string _cleanedPattern;
        private readonly Regex? _regex;
        private readonly MatchType _matchType;

        public Pattern(string cleanedPattern, bool isExclusion)
        {
            _cleanedPattern = cleanedPattern;
            IsExclusion = isExclusion;

            var expression = new StringBuilder("^");
            _matchType = MatchType.Exact;
            var position = 0;
            for (var i = 0; position < cleanedPattern.Length; i++)
            {
                var c = cleanedPattern[position++];
                if (c is '*')
                {
                    if (Peek() is '*')
                    {
                        position++;
                        if (Peek() is '/')
                            position++;

                        if (position >= cleanedPattern.Length)
                        {
                            if (_matchType is MatchType.Exact)
                            {
                                _matchType = MatchType.Prefix;
                            }
                            else
                            {
                                expression.Append(".*");
                                _matchType = MatchType.Regex;
                            }
                        }
                        else
                        {
                            expression.Append("(.*/)?");
                            _matchType = MatchType.Regex;
                        }

                        if (i is 0)
                            _matchType = MatchType.Suffix;
                    }
                    else
                    {
                        expression.Append("[^/]*");
                        _matchType = MatchType.Regex;
                    }
                }
                else if (c is '?')
                {
                    expression.Append("[^/]");
                    _matchType = MatchType.Regex;
                }
                else if (c is '.' or '+' or '(' or ')' or '|' or '{' or '}' or '$')
                {
                    expression.Append('\\').Append(c);
                }
                else if (c is '\\')
                {
                    expression.Append('\\').Append(cleanedPattern[position++]);
                    _matchType = MatchType.Regex;
                }
                else if (c is '[' or ']')
                {
                    expression.Append(c);
                    _matchType = MatchType.Regex;
                }
                else
                {
                    expression.Append(c);
                }
            }

            if (_matchType is MatchType.Regex)
                _regex = new Regex(expression.Append('$').ToString(), RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, Regex.InfiniteMatchTimeout);

            char Peek() => position < cleanedPattern.Length ? cleanedPattern[position] : '\0';
        }

        public bool IsExclusion { get; }

        public bool IsMatch(string path)
        {
            switch (_matchType)
            {
                case MatchType.Exact:
                    return path == _cleanedPattern;

                case MatchType.Prefix:
                    return path.StartsWith(_cleanedPattern[..^2], StringComparison.Ordinal);

                case MatchType.Suffix:
                    var suffix = _cleanedPattern[2..];
                    return path.EndsWith(suffix, StringComparison.Ordinal) || (suffix[0] is '/' && path == suffix[1..]);

                default:
                    return _regex!.IsMatch(path);
            }
        }
    }

    private enum MatchType
    {
        Exact,
        Prefix,
        Suffix,
        Regex,
    }
}
