using System.Text.RegularExpressions;
using Meziantou.Framework.SyntaxHighlighting.Engine;

namespace Meziantou.Framework.SyntaxHighlighting.Languages.Common;

internal static class CommonModes
{
    public const string IdentRe = @"[a-zA-Z]\w*";
    public const string UnderscoreIdentRe = @"[a-zA-Z_]\w*";
    public const string NumberRe = @"\b\d+(\.\d+)?";
    public const string CNumberRe = @"(-?)(\b0[xX][a-fA-F0-9]+|(\b\d+(\.\d*)?|\.\d+)([eE][-+]?\d+)?)";

    /// <summary>The operators after which a regular expression literal can start (highlight.js's <c>RE_STARTERS_RE</c>).</summary>
    public const string ReStartersRe = @"!|!=|!==|%|%=|&|&&|&=|\*|\*=|\+|\+=|,|-|-=|/=|/|:|;|<<|<<=|<=|<|===|==|=|>>>=|>>=|>=|>>>|>>|>|\?|\[|\{|\(|\^|\^=|\||\|=|\|\||~";

    /// <summary>
    /// A <c>TODO:</c>-like marker in a comment, with the spaces before it (highlight.js's
    /// <c>[ ]*(?=(TODO|FIXME|NOTE|BUG|OPTIMIZE|HACK|XXX):)</c>, the spaces going to the comment).
    /// </summary>
    /// <remarks>Declared before the comment modes below, whose initializers use it.</remarks>
    public static Mode DocTag { get; } = new()
    {
        Scope = "doctag",
        Begin = "(?=(TODO|FIXME|NOTE|BUG|OPTIMIZE|HACK|XXX):)",

        // In a case-insensitive grammar, the regex engine would try the pattern at almost every letter of the input.
        BeginLiterals = ["TODO:", "FIXME:", "NOTE:", "BUG:", "OPTIMIZE:", "HACK:", "XXX:"],
        BeginPreceding = PrecedingCharacters.Spaces,
        End = "(TODO|FIXME|NOTE|BUG|OPTIMIZE|HACK|XXX):",
        ExcludeBegin = true,
    };

    /// <summary>
    /// <c>^\s*</c>, restricted to the first line of a run of blank lines.
    /// </summary>
    /// <remarks>
    /// <c>^\s*X</c> is quadratic on a run of blank lines that is not followed by <c>X</c>: every line
    /// start of the run rescans the whole run. When the pattern can match from a line start, it can
    /// also match from the first line of the blank run that precedes it, so the later line starts can
    /// never be the leftmost match. They are rejected, unless the scan started in the middle of the
    /// blank run. <c>X</c> must not start with whitespace.
    /// </remarks>
    public const string IndentedLineStartRe = @"^(?:\G|(?<!^[^\S\n]*\n)|(?<=(?<!^)\G[^\S\n]*\n))\s*";

    /// <summary>
    /// A zero-width assertion to put in front of a pattern that starts with a <paramref name="start"/>
    /// character followed by a greedy run of <paramref name="run"/> characters, and that can only
    /// continue with a character outside of that run.
    /// </summary>
    /// <remarks>
    /// Such a pattern succeeds or fails identically from every position of the run where it can start,
    /// so it is quadratic on a long run that is not followed by the expected text. This assertion only
    /// lets it start at the first of those positions that is not before the scan start: a position is
    /// rejected when an earlier one exists in the same run, at or after the scan start (<c>\G</c>).
    /// Both parameters are the content of a character class (e.g. <c>\w</c>, <c>a-zA-Z_</c>);
    /// <paramref name="start"/> must be a subset of <paramref name="run"/> and defaults to it.
    /// <paramref name="startAssertion"/> is a zero-width assertion the pattern also requires at its
    /// start, such as <c>\b</c>.
    /// </remarks>
    public static string RunStart(string run, string? start = null, string? startAssertion = null)
    {
        if (start is null && startAssertion is null)
            return @"(?:\G|(?<![" + run + "]))";

        // The lookahead keeps the lookbehind, which scans back to the previous start, from running at
        // every position of a run of characters that cannot start the pattern.
        start ??= run;
        return "(?=[" + start + @"])(?:\G|(?<!" + startAssertion + "[" + start + @"](?:(?!\G)[" + run + "])*?))";
    }

    /// <summary>
    /// A zero-width assertion to put in front of a pattern that starts with a <paramref name="quote"/>, continues with
    /// escaped characters and characters that match <paramref name="character"/>, and ends with a quote.
    /// </summary>
    /// <remarks>
    /// From the escaped quotes of a literal that is not closed (<c>'\'\'\'</c>), such a pattern reads the same characters
    /// as from the start of the literal and fails too, so it is quadratic on a long run of them. This assertion rejects
    /// these quotes, unless the literal starts before the scan start (<c>\G</c>). Neither <paramref name="character"/> nor
    /// <paramref name="escaped"/>, the character that can follow a backslash, can match more than one character.
    /// </remarks>
    public static string NotEscapedInLiteral(string quote, string character, string escaped)
    {
        return "(?=" + quote + @")(?:\G|(?<!" + quote + @"(?!\G)(?:(?:\\(?!\G)" + escaped + "|" + character + @")(?!\G))*?\\))";
    }

    /// <summary>
    /// A pattern that matches one of <paramref name="words"/>, written as a prefix tree: <c>b(?:order(?:-top)?|ox)</c>
    /// rather than <c>border-top|border|box</c>. It has no capturing group.
    /// </summary>
    /// <remarks>
    /// <para>
    /// .NET does not factor the shared prefixes of an alternation under <see cref="RegexOptions.IgnoreCase"/>, so a long
    /// list of words is tried word by word at every position. The tree tests each character once.
    /// </para>
    /// <para>
    /// At a given position, the words that can match are prefixes of one another. The tree tries the longest first,
    /// then backtracks to the shorter ones when the rest of the pattern fails, like an alternation whose longer words
    /// come before their prefixes (an ordinal descending sort). When <paramref name="caseInsensitive"/> is set, the
    /// words are lowercased so that the words that differ only by case share their branch. They must then be ASCII:
    /// two different lowercase ASCII characters are never equal when the case is ignored, so at most one branch of a
    /// node can match a character, which makes the words that match prefixes of one another.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentException"><paramref name="caseInsensitive"/> is set and a word is not ASCII.</exception>
    public static string PrefixTree(IEnumerable<string> words, bool caseInsensitive)
    {
        var root = new PrefixTreeNode();
        foreach (var word in words)
        {
            if (caseInsensitive && !Ascii.IsValid(word))
                throw new ArgumentException($"The word '{word}' is not ASCII.", nameof(words));

            var node = root;
            foreach (var c in caseInsensitive ? word.ToLowerInvariant() : word)
            {
                if (!node.Children.TryGetValue(c, out var child))
                {
                    child = new PrefixTreeNode();
                    node.Children.Add(c, child);
                }

                node = child;
            }

            node.IsWord = true;
        }

        var sb = new StringBuilder();
        AppendPrefixTree(sb, root);
        return sb.ToString();
    }

    private static void AppendPrefixTree(StringBuilder sb, PrefixTreeNode node)
    {
        if (node.Children.Count == 0)
            return;

        // The end of a word comes after the longer words, which are tried first
        var group = node.IsWord || node.Children.Count > 1;
        if (group)
        {
            sb.Append("(?:");
        }

        var first = true;
        foreach (var (c, child) in node.Children)
        {
            if (!first)
            {
                sb.Append('|');
            }

            first = false;
            sb.Append(Regex.Escape(c.ToString()));
            AppendPrefixTree(sb, child);
        }

        if (group)
        {
            sb.Append(')');
            if (node.IsWord)
            {
                sb.Append('?');
            }
        }
    }

    private sealed class PrefixTreeNode
    {
        public SortedDictionary<char, PrefixTreeNode> Children { get; } = [];

        public bool IsWord { get; set; }
    }

    public static readonly Mode BackslashEscape = new()
    {
        Begin = @"\\[\s\S]",
    };

    public static Mode QuoteStringMode { get; } = new()
    {
        Scope = "string",
        Begin = "\"",
        End = "\"",
        Illegal = @"\n",
        Contains = [BackslashEscape],
    };

    public static Mode AposStringMode { get; } = new()
    {
        Scope = "string",
        Begin = "'",
        End = "'",
        Illegal = @"\n",
        Contains = [BackslashEscape],
    };

    public static Mode CLineCommentMode { get; } = Comment("//", "$");

    public static Mode CBlockCommentMode { get; } = Comment(@"/\*", @"\*/");

    public static Mode HashCommentMode { get; } = Comment("#", "$");

    public static Mode NumberMode { get; } = new()
    {
        Scope = "number",
        Begin = NumberRe,
    };

    public static Mode CNumberMode { get; } = new()
    {
        Scope = "number",
        Begin = CNumberRe,
    };

    public static Mode TitleMode { get; } = new()
    {
        Scope = "title",
        Begin = IdentRe,
    };

    public static Mode UnderscoreTitleMode { get; } = new()
    {
        Scope = "title",
        Begin = UnderscoreIdentRe,
    };

    public static Mode Comment(string begin, string end, bool returnBegin = false, IList<Mode>? extraContains = null, string? illegal = null)
    {
        var contains = new List<Mode>();
        if (extraContains is not null)
            contains.AddRange(extraContains);
        contains.Add(DocTag);

        return new Mode
        {
            Scope = "comment",
            Begin = begin,
            End = end,
            ReturnBegin = returnBegin,
            Illegal = illegal,
            Contains = contains,
        };
    }
}
