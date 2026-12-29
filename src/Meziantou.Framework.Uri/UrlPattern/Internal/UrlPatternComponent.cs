using System.Text.RegularExpressions;

namespace Meziantou.Framework.UrlPatternInternal;

// https://urlpattern.spec.whatwg.org/#url-pattern-struct

/// <summary>A component represents one part of a URL pattern (protocol, hostname, etc.).</summary>
/// <remarks>
/// <see href="https://urlpattern.spec.whatwg.org/#component">WHATWG URL Pattern Spec - Component</see>
/// </remarks>
internal sealed class UrlPatternComponent
{
    // The regular expression of a component that matches anything: "*", "(.*)" or ":name(.*)"
    private const string AnyRegularExpression = @"\A(.*)\z";

    private readonly ComponentMatchKind _matchKind;
    private readonly string? _literal;
    private readonly PartListMatcher? _partListMatcher;

    private UrlPatternComponent(string patternString, Regex regularExpression, List<string> groupNameList, List<bool> emptyGroupIsUnmatchedList, bool hasRegexpGroups, ComponentMatchKind matchKind, string? literal, PartListMatcher? partListMatcher)
    {
        PatternString = patternString;
        RegularExpression = regularExpression;
        GroupNameList = groupNameList;
        EmptyGroupIsUnmatchedList = emptyGroupIsUnmatchedList;
        HasRegexpGroups = hasRegexpGroups;
        _matchKind = matchKind;
        _literal = literal;
        _partListMatcher = partListMatcher;
    }

    /// <summary>How a component decides whether an input matches.</summary>
    private enum ComponentMatchKind
    {
        /// <summary>Only the regular expression can tell.</summary>
        RegularExpression,

        /// <summary>The regular expression could backtrack a lot: <see cref="PartListMatcher"/> gives the same result without running it.</summary>
        PartList,

        /// <summary>The regular expression is <c>\A(.*)\z</c>: it matches any input without a line feed, the only character <c>.</c> excludes.</summary>
        AnyWithoutLineFeed,

        /// <summary>The regular expression matches one string only, compared ordinally.</summary>
        Literal,
    }

    /// <summary>Gets the pattern string.</summary>
    public string PatternString { get; }

    /// <summary>Gets the regular expression of the component. It can take a very long time to run: use <see cref="IsMatch(string)"/> to match an input.</summary>
    public Regex RegularExpression { get; }

    /// <summary>Gets the list of group names.</summary>
    public List<string> GroupNameList { get; }

    /// <summary>Gets, for each group, whether an empty capture means that the group did not participate in the match.</summary>
    /// <remarks>
    /// JavaScript rejects an iteration of a quantified atom that consumes nothing, so the group of an optional part
    /// without prefix and suffix is undefined when it would capture the empty string. .NET accepts that iteration.
    /// </remarks>
    public List<bool> EmptyGroupIsUnmatchedList { get; }

    /// <summary>Gets whether this component has regexp groups.</summary>
    public bool HasRegexpGroups { get; }

    /// <summary>Compiles a component from an input pattern string.</summary>
    /// <param name="input">The pattern string of the component.</param>
    /// <param name="encodingCallback">Canonicalizes each fixed-text part of the pattern, or <see langword="null"/> when the component needs no canonicalization.</param>
    /// <param name="options">The options controlling the delimiter, the prefix and the case sensitivity.</param>
    /// <remarks>
    /// <see href="https://urlpattern.spec.whatwg.org/#compile-a-component">WHATWG URL Pattern Spec - Compile a component</see>
    /// </remarks>
    public static UrlPatternComponent Compile(string input, Func<string, string>? encodingCallback, PatternOptions options)
    {
        var tokenizer = new Tokenizer(input, TokenizePolicy.Strict);
        var tokenList = tokenizer.Tokenize();

        var parser = new PatternParser(tokenList, encodingCallback, options);
        var partList = parser.Parse();

        var (regexpString, nameList, emptyGroupIsUnmatchedList) = GenerateRegularExpressionAndNameList(partList, options);

        var regexOptions = RegexOptions.CultureInvariant;
        if (options.IgnoreCase)
        {
            regexOptions |= RegexOptions.IgnoreCase;
        }

        Regex regularExpression;
        try
        {
            regularExpression = new Regex(regexpString, regexOptions, Timeout.InfiniteTimeSpan);
        }
        catch (ArgumentException ex)
        {
            throw new UrlPatternException($"Invalid regular expression: {regexpString}", ex);
        }

        var patternString = GeneratePatternString(partList, options);

        var hasRegexpGroups = false;
        foreach (var part in partList)
        {
            if (part.Type == PartType.Regexp)
            {
                hasRegexpGroups = true;
                break;
            }
        }

        var (matchKind, literal) = GetMatchKind(regexpString, partList, options);
        PartListMatcher? partListMatcher = null;
        if (matchKind is ComponentMatchKind.RegularExpression && PartListMatcher.IsRequired(partList, options))
        {
            matchKind = ComponentMatchKind.PartList;
            partListMatcher = PartListMatcher.Create(partList, options);
        }

        return new UrlPatternComponent(patternString, regularExpression, nameList, emptyGroupIsUnmatchedList, hasRegexpGroups, matchKind, literal, partListMatcher);
    }

    /// <summary>Gets whether <see cref="CanMatch(string)"/> decides, with a simple check.</summary>
    public bool IsTrivial => _matchKind is ComponentMatchKind.AnyWithoutLineFeed or ComponentMatchKind.Literal;

    /// <summary>Gets whether <see cref="PartListMatcher"/> matches the input instead of the regular expression.</summary>
    public bool UsesPartListMatcher => _partListMatcher is not null;

    /// <summary>Gets whether the input can match the component, without running the regular expression when the component is trivial.</summary>
    /// <param name="input">The component value.</param>
    /// <returns>
    /// <see langword="false"/> if the input does not match; <see langword="true"/> if it matches, or if only
    /// <see cref="ConfirmMatch(string)"/> can tell.
    /// </returns>
    public bool CanMatch(string input)
    {
        return _matchKind switch
        {
            ComponentMatchKind.AnyWithoutLineFeed => !input.Contains('\n', StringComparison.Ordinal),
            ComponentMatchKind.Literal => string.Equals(input, _literal, StringComparison.Ordinal),
            _ => true,
        };
    }

    /// <summary>Gets whether an input for which <see cref="CanMatch(string)"/> returned <see langword="true"/> matches the component.</summary>
    /// <param name="input">The component value.</param>
    /// <returns><see langword="true"/> if the input matches; otherwise, <see langword="false"/>.</returns>
    public bool ConfirmMatch(string input)
    {
        if (_partListMatcher is not null)
            return _partListMatcher.IsMatch(input);

        return _matchKind is not ComponentMatchKind.RegularExpression || RegularExpression.IsMatch(input);
    }

    /// <summary>Gets whether the input matches the component.</summary>
    /// <param name="input">The component value.</param>
    /// <returns><see langword="true"/> if the input matches; otherwise, <see langword="false"/>.</returns>
    public bool IsMatch(string input) => CanMatch(input) && ConfirmMatch(input);

    /// <summary>Matches an input for which <see cref="CanMatch(string)"/> returned <see langword="true"/>.</summary>
    /// <param name="input">The component value.</param>
    /// <param name="match">The groups of the match.</param>
    /// <returns><see langword="true"/> if the input matches; otherwise, <see langword="false"/>.</returns>
    public bool TryMatch(string input, out UrlPatternComponentMatch match)
    {
        if (_partListMatcher is not null)
            return _partListMatcher.TryMatch(input, out match);

        if (_matchKind is ComponentMatchKind.Literal)
        {
            match = default;
            return true;
        }

        var regexMatch = RegularExpression.Match(input);
        match = new UrlPatternComponentMatch(regexMatch);
        return regexMatch.Success;
    }

    /// <summary>Recognizes the components whose regular expression can be replaced with a simpler check.</summary>
    private static (ComponentMatchKind MatchKind, string? Literal) GetMatchKind(string regexpString, List<Part> partList, PatternOptions options)
    {
        // The case does not matter to ".", and the regular expression has neither RegexOptions.Singleline nor RegexOptions.Multiline
        if (regexpString == AnyRegularExpression)
            return (ComponentMatchKind.AnyWithoutLineFeed, null);

        // Each fixed-text part without modifier is escaped as is between \A and \z, so the regular expression matches only their concatenation
        var literal = new StringBuilder();
        foreach (var part in partList)
        {
            if (part.Type != PartType.FixedText || part.Modifier != PartModifier.None)
                return (ComponentMatchKind.RegularExpression, null);

            literal.Append(part.Value);
        }

        // Ignoring the case, a non-empty literal matches other strings, but the empty string still matches only itself
        if (options.IgnoreCase && literal.Length > 0)
            return (ComponentMatchKind.RegularExpression, null);

        return (ComponentMatchKind.Literal, literal.ToString());
    }

    /// <summary>Generates a regular expression and name list from a part list.</summary>
    /// <remarks>
    /// <see href="https://urlpattern.spec.whatwg.org/#generate-a-regular-expression-and-name-list">WHATWG URL Pattern Spec - Generate a regular expression and name list</see>
    /// </remarks>
    private static (string RegexpString, List<string> NameList, List<bool> EmptyGroupIsUnmatchedList) GenerateRegularExpressionAndNameList(List<Part> partList, PatternOptions options)
    {
        // \A and \z rather than ^ and $: in .NET, $ also matches immediately before a trailing "\n",
        // so "/admin\n" would match a pattern of "/admin". The spec's regexes are evaluated in
        // JavaScript, where $ without the m flag anchors to the very end of the input.
        var result = new StringBuilder("\\A");
        var nameList = new List<string>();
        var emptyGroupIsUnmatchedList = new List<bool>();

        foreach (var part in partList)
        {
            if (part.Type == PartType.FixedText)
            {
                if (part.Modifier == PartModifier.None)
                {
                    result.Append(PatternParser.EscapeRegexpString(part.Value));
                }
                else
                {
                    result.Append("(?:");
                    result.Append(PatternParser.EscapeRegexpString(part.Value));
                    result.Append(')');
                    result.Append(ConvertModifierToString(part.Modifier));
                }

                continue;
            }

            nameList.Add(part.Name);
            emptyGroupIsUnmatchedList.Add(part.Modifier is PartModifier.Optional && string.IsNullOrEmpty(part.Prefix) && string.IsNullOrEmpty(part.Suffix));

            var regexpValue = part.Value;
            if (part.Type == PartType.SegmentWildcard)
            {
                regexpValue = GenerateSegmentWildcardRegexp(options);
            }
            else if (part.Type == PartType.FullWildcard)
            {
                regexpValue = ".*";
            }

            if (string.IsNullOrEmpty(part.Prefix) && string.IsNullOrEmpty(part.Suffix))
            {
                // No prefix or suffix
                if (part.Modifier is PartModifier.None or PartModifier.Optional)
                {
                    result.Append('(');
                    result.Append(regexpValue);
                    result.Append(')');

                    // The spec writes "(.*)?", but ".*" already matches nothing: the quantifier only adds a second way to match
                    // nothing at the same position, so k optional wildcards would take 2^k times longer to reject an input
                    if (part.Type is not PartType.FullWildcard)
                    {
                        result.Append(ConvertModifierToString(part.Modifier));
                    }
                }
                else
                {
                    result.Append(GenerateRepeatedRegexp(part, options));
                }

                continue;
            }

            if (part.Modifier is PartModifier.None or PartModifier.Optional)
            {
                // Non-repeating parts with prefix or suffix
                result.Append("(?:");
                result.Append(PatternParser.EscapeRegexpString(part.Prefix));
                result.Append('(');
                result.Append(regexpValue);
                result.Append(')');
                result.Append(PatternParser.EscapeRegexpString(part.Suffix));
                result.Append(')');
                result.Append(ConvertModifierToString(part.Modifier));
                continue;
            }

            // Repeating parts with prefix or suffix
            result.Append("(?:");
            result.Append(PatternParser.EscapeRegexpString(part.Prefix));
            result.Append("((?:");
            result.Append(regexpValue);
            result.Append(")(?:");
            result.Append(PatternParser.EscapeRegexpString(part.Suffix));
            result.Append(PatternParser.EscapeRegexpString(part.Prefix));
            result.Append("(?:");
            result.Append(regexpValue);
            result.Append("))*)");
            result.Append(PatternParser.EscapeRegexpString(part.Suffix));
            result.Append(')');

            if (part.Modifier == PartModifier.ZeroOrMore)
            {
                result.Append('?');
            }
        }

        result.Append("\\z");
        return (result.ToString(), nameList, emptyGroupIsUnmatchedList);
    }

    /// <summary>Generates the regular expression of a repeated group without prefix and suffix.</summary>
    /// <remarks>
    /// The spec writes <c>((?:[^/]+?)+)</c>, a quantifier in a quantifier, which takes an exponential time to reject an input:
    /// there are 2^n ways to split n characters into repetitions. Without any separator, repeating a wildcard gives a longer
    /// wildcard, and the outer quantifier makes it greedy, so a single quantifier matches the same strings with the same groups.
    /// </remarks>
    private static string GenerateRepeatedRegexp(Part part, PatternOptions options)
    {
        return part.Type switch
        {
            PartType.FullWildcard => "(.*)",
            PartType.SegmentWildcard => "(" + GenerateSegmentCharacterClass(options) + ConvertModifierToString(part.Modifier) + ")",
            _ => "((?:" + part.Value + ")" + ConvertModifierToString(part.Modifier) + ")",
        };
    }

    /// <summary>Generates a pattern string from a part list.</summary>
    /// <remarks>
    /// <see href="https://urlpattern.spec.whatwg.org/#generate-a-pattern-string">WHATWG URL Pattern Spec - Generate a pattern string</see>
    /// </remarks>
    private static string GeneratePatternString(List<Part> partList, PatternOptions options)
    {
        var result = new StringBuilder();

        for (var index = 0; index < partList.Count; index++)
        {
            var part = partList[index];
            var previousPart = index > 0 ? partList[index - 1] : null;
            var nextPart = index < partList.Count - 1 ? partList[index + 1] : null;

            if (part.Type == PartType.FixedText)
            {
                if (part.Modifier == PartModifier.None)
                {
                    result.Append(PatternParser.EscapePatternString(part.Value));
                    continue;
                }

                result.Append('{');
                result.Append(PatternParser.EscapePatternString(part.Value));
                result.Append('}');
                result.Append(ConvertModifierToString(part.Modifier));
                continue;
            }

            var customName = !string.IsNullOrEmpty(part.Name) && !char.IsDigit(part.Name[0]);

            var needsGrouping = false;
            if (!string.IsNullOrEmpty(part.Suffix) ||
                (!string.IsNullOrEmpty(part.Prefix) && part.Prefix != options.PrefixCodePoint))
            {
                needsGrouping = true;
            }

            if (!needsGrouping && customName && part.Type == PartType.SegmentWildcard && part.Modifier == PartModifier.None && nextPart is not null && string.IsNullOrEmpty(nextPart.Prefix) && string.IsNullOrEmpty(nextPart.Suffix))
            {
                if (nextPart.Type == PartType.FixedText)
                {
                    needsGrouping = !string.IsNullOrEmpty(nextPart.Value) && IsValidNameCodePoint(nextPart.Value[0], firstCodePoint: false);
                }
                else
                {
                    needsGrouping = !string.IsNullOrEmpty(nextPart.Name) && char.IsDigit(nextPart.Name[0]);
                }
            }

            if (!needsGrouping && string.IsNullOrEmpty(part.Prefix) && previousPart is not null && previousPart.Type == PartType.FixedText && !string.IsNullOrEmpty(previousPart.Value) && previousPart.Value[^1].ToString() == options.PrefixCodePoint)
            {
                needsGrouping = true;
            }

            if (needsGrouping)
            {
                result.Append('{');
            }

            result.Append(PatternParser.EscapePatternString(part.Prefix));

            if (customName)
            {
                result.Append(':');
                result.Append(part.Name);
            }

            if (part.Type == PartType.Regexp)
            {
                result.Append('(');
                result.Append(part.Value);
                result.Append(')');
            }
            else if (part.Type == PartType.SegmentWildcard && !customName)
            {
                result.Append('(');
                result.Append(GenerateSegmentWildcardRegexp(options));
                result.Append(')');
            }
            else if (part.Type == PartType.FullWildcard)
            {
                if (!customName && (previousPart is null || previousPart.Type == PartType.FixedText || previousPart.Modifier != PartModifier.None || needsGrouping || !string.IsNullOrEmpty(part.Prefix)))
                {
                    result.Append('*');
                }
                else
                {
                    result.Append("(.*)");
                }
            }

            if (part.Type == PartType.SegmentWildcard && customName && !string.IsNullOrEmpty(part.Suffix) && IsValidNameCodePoint(part.Suffix[0], firstCodePoint: false))
            {
                result.Append('\\');
            }

            result.Append(PatternParser.EscapePatternString(part.Suffix));

            if (needsGrouping)
            {
                result.Append('}');
            }

            result.Append(ConvertModifierToString(part.Modifier));
        }

        return result.ToString();
    }

    /// <summary>Generates the segment wildcard regexp.</summary>
    private static string GenerateSegmentWildcardRegexp(PatternOptions options) => GenerateSegmentCharacterClass(options) + "+?";

    /// <summary>Generates the regexp that matches one character of a segment.</summary>
    private static string GenerateSegmentCharacterClass(PatternOptions options)
    {
        // Note: In JavaScript regex, [^] matches any character including newline.
        // In .NET regex, [^] is invalid. We use [\s\S] instead which has the same effect.
        if (string.IsNullOrEmpty(options.DelimiterCodePoint))
        {
            return "[\\s\\S]";
        }

        return "[^" + PatternParser.EscapeRegexpString(options.DelimiterCodePoint) + "]";
    }

    /// <summary>Converts a modifier to its string representation.</summary>
    /// <remarks>
    /// <see href="https://urlpattern.spec.whatwg.org/#convert-a-modifier-to-a-string">WHATWG URL Pattern Spec - Convert a modifier to a string</see>
    /// </remarks>
    private static string ConvertModifierToString(PartModifier modifier)
    {
        return modifier switch
        {
            PartModifier.ZeroOrMore => "*",
            PartModifier.Optional => "?",
            PartModifier.OneOrMore => "+",
            _ => "",
        };
    }

    /// <summary>Determines if a code point is valid for a name.</summary>
    private static bool IsValidNameCodePoint(char codePoint, bool firstCodePoint)
    {
        if (firstCodePoint)
        {
            return char.IsLetter(codePoint) || codePoint == '_' || codePoint == '$';
        }

        return char.IsLetterOrDigit(codePoint) || codePoint == '_' || codePoint == '$';
    }
}
