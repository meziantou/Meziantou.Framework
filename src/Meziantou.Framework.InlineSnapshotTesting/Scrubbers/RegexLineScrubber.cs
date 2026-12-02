using System.Text.RegularExpressions;

namespace Meziantou.Framework.InlineSnapshotTesting;

/// <summary>Removes the lines matching a regular expression, without creating a string per line.</summary>
internal sealed class RegexLineScrubber : LineScrubber
{
    private readonly Regex _regex;

    public RegexLineScrubber(Regex regex)
    {
        _regex = regex;
    }

    protected override bool TryScrubLine(ReadOnlySpan<char> line, out string? newLine)
    {
        newLine = null;
        return _regex.IsMatch(line);
    }
}
