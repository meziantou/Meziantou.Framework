using System.Text.RegularExpressions;

namespace Meziantou.Framework.SyntaxHighlighting.Engine;

/// <summary>
/// Answers "is this Markdown emphasis closed before the end of its paragraph" in O(log n).
/// </summary>
/// <remarks>
/// An emphasis only starts when it is closed. Looking for the closing delimiter with a lookahead reads the rest of the
/// paragraph from each delimiter that opens nothing, which is quadratic. The closing delimiters and the ends of the
/// paragraphs are indexed once per input instead.
/// </remarks>
internal sealed partial class MarkdownEmphasisIndex(string input)
{
    private const string Punctuation = @"\p{P}\p{S}";
    private const string PunctuationExceptStar = @"[\p{P}\p{S}-[*]]";
    private const string WordCharacter = @"[^\s" + Punctuation + "]";

    // The rules of CommonMark for the characters around a run of delimiters. An opening run is not followed by whitespace,
    // and when it is followed by a punctuation character, it follows whitespace or another one (`*.cs` in `(*.cs)`). A
    // closing one is the opposite. `_` does nothing inside a word.
    internal const string StarOpening = @"\*(?![*\s])(?:(?!" + PunctuationExceptStar + @")|(?<!" + WordCharacter + @"\*+))";
    internal const string StrongStarOpening = @"\*\*(?!\s|\*\*)(?:(?!\*?" + PunctuationExceptStar + @")|(?<!" + WordCharacter + @"\*+))";
    internal const string UnderscoreOpening = @"_(?![_\s])(?<!" + WordCharacter + @"_+)";
    internal const string StrongUnderscoreOpening = @"__(?!\s|__)(?<!" + WordCharacter + @"_+)";

    // The two characters of a run of two delimiters do not close a simple emphasis: they close a strong one. The first
    // one of a run of three does (`***a***` is an emphasis in a strong text).
    internal const string StarClosing = @"\*(?<!\s\*)(?:(?<!" + PunctuationExceptStar + @"\*{1,3})|(?!\*{0,3}" + WordCharacter + @"))(?!\*(?!\*))(?<!(?<!\*)\*\*)";
    internal const string StrongStarClosing = @"\*\*(?<!\s\*\*)(?:(?<!" + PunctuationExceptStar + @"\*{2,3})|(?!\*{0,3}" + WordCharacter + "))";
    internal const string UnderscoreClosing = @"_(?<!\s_)(?!_{0,3}" + WordCharacter + @")(?!_(?!_))(?<!(?<!_)__)";
    internal const string StrongUnderscoreClosing = @"__(?<!\s__)(?!_{0,3}" + WordCharacter + ")";

    /// <summary>A line that ends the paragraph before it: a blank line, a heading, a list item or a code fence.</summary>
    internal const string ParagraphEnd = @"^(?=[ \t]*$|[ ]{0,3}(?:#{1,6}(?:[ \t]|$)|(?:[-+*]|[0-9]{1,9}[.)])[ \t]|`{3}|~{3}))";

    /// <summary>A backslash and the punctuation character it escapes.</summary>
    internal const string Escape = @"\\[!-/:-@\[-`{-~]";

    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.Multiline;

    private List<int>? _paragraphEnds;
    private List<int>? _starClosings;
    private List<int>? _strongStarClosings;
    private List<int>? _underscoreClosings;
    private List<int>? _strongUnderscoreClosings;

    /// <summary>Whether the delimiter at <paramref name="index"/> is closed in its paragraph.</summary>
    public bool IsClosed(int index, int length)
    {
        var closings = (input[index], length) switch
        {
            ('*', 1) => _starClosings ??= FindClosings(StarClosingPattern()),
            ('*', _) => _strongStarClosings ??= FindClosings(StrongStarClosingPattern()),
            (_, 1) => _underscoreClosings ??= FindClosings(UnderscoreClosingPattern()),
            _ => _strongUnderscoreClosings ??= FindClosings(StrongUnderscoreClosingPattern()),
        };

        var closing = FirstAtOrAfter(closings, index + length + 1);
        if (closing < 0)
            return false;

        var paragraphEnd = FirstAtOrAfter(_paragraphEnds ??= FindParagraphEnds(), index + length);
        return paragraphEnd < 0 || closing < paragraphEnd;
    }

    private static int FirstAtOrAfter(List<int> indexes, int index)
    {
        var position = indexes.BinarySearch(index);
        if (position < 0)
        {
            position = ~position;
        }

        return position < indexes.Count ? indexes[position] : -1;
    }

    private List<int> FindClosings(Regex pattern)
    {
        var result = new List<int>();
        foreach (var match in pattern.EnumerateMatches(input))
        {
            if (input[match.Index] is not '\\')
            {
                result.Add(match.Index);
            }
        }

        return result;
    }

    private List<int> FindParagraphEnds()
    {
        var result = new List<int>();
        foreach (var match in ParagraphEndPattern().EnumerateMatches(input))
        {
            // A heading is a single line, so the paragraph also ends at the end of its line
            var lineEnd = input.AsSpan(match.Index).IndexOf('\n');
            result.Add(match.Index);
            if (lineEnd > 0 && input.AsSpan(match.Index, lineEnd).TrimStart(' ').StartsWith('#'))
            {
                result.Add(match.Index + lineEnd);
            }
        }

        return result;
    }

    [GeneratedRegex(ParagraphEnd, Options, matchTimeoutMilliseconds: -1)]
    private static partial Regex ParagraphEndPattern();

    [GeneratedRegex(Escape + "|" + StarClosing, Options, matchTimeoutMilliseconds: -1)]
    private static partial Regex StarClosingPattern();

    [GeneratedRegex(Escape + "|" + StrongStarClosing, Options, matchTimeoutMilliseconds: -1)]
    private static partial Regex StrongStarClosingPattern();

    [GeneratedRegex(Escape + "|" + UnderscoreClosing, Options, matchTimeoutMilliseconds: -1)]
    private static partial Regex UnderscoreClosingPattern();

    [GeneratedRegex(Escape + "|" + StrongUnderscoreClosing, Options, matchTimeoutMilliseconds: -1)]
    private static partial Regex StrongUnderscoreClosingPattern();
}
