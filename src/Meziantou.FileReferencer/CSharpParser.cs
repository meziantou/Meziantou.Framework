using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace Meziantou.FileReferencer;

[SuppressMessage("Security", "MA0009:Add regex evaluation timeout", Justification = "The tool only processes files that the user chooses, one line at a time")]
internal sealed partial class CSharpParser : Parser
{
    [GeneratedRegex($"^\\s*#region(\\s|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline | RegexOptions.ExplicitCapture)]
    private static partial Regex CSharpRegionRegexStart { get; }

    private Regex? _endRegex;
    private int _regionCount;

    public override ReferenceMatch? MatchStart(string line)
    {
        var match = Regexes.CSharpRegionRegexStart.Match(line);
        if (match.Success)
        {
            _regionCount++;
            _endRegex = Regexes.CSharpRegionRegexEnd;
            return ReferenceMatch.Create(match);
        }

        match = Regexes.DoubleSlashRegexStart.Match(line);
        if (match.Success)
        {
            _regionCount = 0;
            _endRegex = Regexes.DoubleSlashRegexEnd;
            return ReferenceMatch.Create(match);
        }

        match = Regexes.SlashStarRegexStart.Match(line);
        if (match.Success)
        {
            _regionCount = 0;
            _endRegex = Regexes.SlashStarRegexEnd;
            return ReferenceMatch.Create(match);
        }

        return null;
    }

    public override bool MatchEnd(string line)
    {
        Debug.Assert(_endRegex is not null);
        if (_regionCount > 0)
        {
            if (CSharpRegionRegexStart.IsMatch(line))
            {
                // If we are in a region, we don't match the end of the region
                _regionCount++;
                return false;
            }
        }

        var match = _endRegex.Match(line);
        if (match.Success)
        {
            _regionCount--;

            if (_regionCount <= 0)
            {
                _endRegex = null;
                return true;
            }
        }

        return false;
    }
}
