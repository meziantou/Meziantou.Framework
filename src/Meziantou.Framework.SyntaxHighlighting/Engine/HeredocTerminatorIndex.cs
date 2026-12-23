using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Meziantou.Framework.SyntaxHighlighting.Engine;

/// <summary>
/// Answers "does a later line terminate the heredoc <c>name</c>" in O(name length).
/// </summary>
/// <remarks>
/// A heredoc is only recognized when its terminator exists, so that <c>x &lt;&lt; y</c> is not one. Looking for the
/// terminator with a lookahead reads the rest of the input from each <c>&lt;&lt;name</c> that has none, which is quadratic.
/// The last line that starts with each word is indexed once per input instead.
/// </remarks>
internal sealed partial class HeredocTerminatorIndex
{
    private readonly Dictionary<string, LastLines> _lines = new(StringComparer.Ordinal);

    public HeredocTerminatorIndex(string input)
    {
        var lookup = _lines.GetAlternateLookup<ReadOnlySpan<char>>();
        var lineStart = 0;
        while (lineStart < input.Length)
        {
            var line = input.AsSpan(lineStart);
            var length = line.IndexOf('\n');
            if (length >= 0)
            {
                line = line[..length];
            }

            var content = line.TrimStart();
            var word = GetWord(content);
            if (!word.IsEmpty)
            {
                ref var lastLines = ref CollectionsMarshal.GetValueRefOrAddDefault(lookup, word, out var exists);
                lastLines = new LastLines(StartingWith: lineStart, Whole: word.Length == content.Length ? lineStart : (exists ? lastLines.Whole : -1));
            }

            if (length < 0)
                break;

            lineStart += length + 1;
        }
    }

    /// <param name="input">The input the index was created from.</param>
    /// <param name="nameIndex">The index of the name of the heredoc, after its opening quote.</param>
    /// <param name="wholeLine">Whether the terminator must be alone on its line, apart from its indentation.</param>
    public bool HasTerminator(string input, int nameIndex, bool wholeLine)
    {
        var name = GetWord(input.AsSpan(nameIndex));
        if (name.IsEmpty || !_lines.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(name, out var lastLines))
            return false;

        // A line that starts after the name is after the line of the heredoc.
        return (wholeLine ? lastLines.Whole : lastLines.StartingWith) > nameIndex;
    }

    private static ReadOnlySpan<char> GetWord(ReadOnlySpan<char> text)
    {
        foreach (var match in WordPattern().EnumerateMatches(text))
            return text[..match.Length];

        return [];
    }

    [GeneratedRegex(@"\A\w+", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: -1)]
    private static partial Regex WordPattern();

    /// <param name="StartingWith">The start of the last line whose first word is the terminator.</param>
    /// <param name="Whole">The start of the last line that only has the terminator, or -1.</param>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct LastLines(int StartingWith, int Whole);
}
