using System.Runtime.InteropServices;

namespace Meziantou.Framework.Globbing.Internals;

/// <summary>Counts the patterns that a <see cref="GlobDialect.Standard"/> pattern expands into, without parsing them.</summary>
internal static class BraceExpansionCounter
{
    /// <summary>Counts the patterns that <paramref name="text"/> expands into, including the ones that still hold a brace expression to expand.</summary>
    /// <param name="count">The number of patterns, or <see cref="int.MaxValue"/> when it is higher.</param>
    /// <param name="depth">The highest number of brace expressions that are expanded one after the other to get a pattern.</param>
    /// <returns><see langword="false"/> when a brace or bracket expression is not complete or when the braces are nested too deeply.</returns>
    public static bool TryCount(ReadOnlySpan<char> text, out int count, out int depth)
    {
        var index = 0;
        var result = TryCount(text, ref index, nestingDepth: 0, out var patterns);
        count = patterns.Total;
        depth = patterns.Depth;
        return result;
    }

    /// <summary>Reads the text up to its end, or up to the ',' or '}' that ends the alternative when it is in a brace expression.</summary>
    private static bool TryCount(ReadOnlySpan<char> text, ref int index, int nestingDepth, out PatternCount count)
    {
        count = PatternCount.None;
        while (index < text.Length)
        {
            switch (text[index])
            {
                case ',' or '}' when nestingDepth > 0:
                    return true;

                case '\\':
                    // An escaped '/' is a separator too
                    count.RequiresExpansion |= index + 1 < text.Length && text[index + 1] is '/';
                    index += 2;
                    break;

                case '/':
                    count.RequiresExpansion = true;
                    index++;
                    break;

                case '*' when index + 1 < text.Length && text[index + 1] is '*':
                    count.RequiresExpansion = true;
                    index += 2;
                    break;

                case '[':
                    var length = GetBracketExpressionLength(text[index..]);
                    if (length < 0)
                        return false;

                    index += length;
                    break;

                case '{':
                    if (nestingDepth >= GlobParser.MaxBraceNestingDepth)
                        return false;

                    var alternatives = new PatternCount();
                    do
                    {
                        // Skip the '{' or the ','
                        index++;
                        if (!TryCount(text, ref index, nestingDepth + 1, out var alternative))
                            return false;

                        alternatives.AddAlternative(alternative);
                    }
                    while (text[index] is ',');

                    index++;
                    if (alternatives.RequiresExpansion)
                    {
                        count.Append(alternatives);
                    }

                    break;

                default:
                    index++;
                    break;
            }
        }

        return nestingDepth == 0;
    }

    /// <summary>Gets the length of the bracket expression that starts the text, or -1 when it is not complete.</summary>
    private static int GetBracketExpressionLength(ReadOnlySpan<char> text)
    {
        // A ']' that comes first is an ordinary character. Any other ']' ends the expression, as the Standard dialect has
        // no escape sequence nor character class there, and as a '-' before a ']' does not make a range.
        var start = text is ['[', '!', ..] ? 3 : 2;
        if (start >= text.Length)
            return -1;

        var length = text[start..].IndexOf(']');
        return length < 0 ? -1 : start + length + 1;
    }

    /// <summary>The number of patterns that a text expands into.</summary>
    [StructLayout(LayoutKind.Auto)]
    private struct PatternCount
    {
        public static PatternCount None => new() { Expanded = 1 };

        /// <summary>The number of patterns without any brace expression to expand.</summary>
        public int Expanded { get; private set; }

        /// <summary>The number of patterns parsed to get them.</summary>
        public int Total { get; private set; }

        /// <summary>The highest number of brace expressions expanded to get a pattern.</summary>
        public int Depth { get; private set; }

        public bool RequiresExpansion { get; set; }

        /// <summary>Adds an alternative to a brace expression.</summary>
        public void AddAlternative(PatternCount alternative)
        {
            Expanded = Add(Expanded, alternative.Expanded);
            Total = Add(Total, Add(alternative.Total, 1));
            Depth = Math.Max(Depth, alternative.Depth);
            RequiresExpansion |= alternative.RequiresExpansion;
        }

        /// <summary>Appends a brace expression to expand: each of its patterns is followed by the text that comes next.</summary>
        public void Append(PatternCount alternatives)
        {
            Total = Add(Total, Multiply(Expanded, alternatives.Total));
            Expanded = Multiply(Expanded, alternatives.Expanded);
            Depth = Add(Depth, Add(alternatives.Depth, 1));
            RequiresExpansion = true;
        }

        private static int Add(int left, int right) => (int)Math.Min((long)left + right, int.MaxValue);

        private static int Multiply(int left, int right) => (int)Math.Min((long)left * right, int.MaxValue);
    }
}
