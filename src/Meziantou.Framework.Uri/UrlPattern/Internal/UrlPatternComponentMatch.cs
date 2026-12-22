using System.Text.RegularExpressions;

namespace Meziantou.Framework.UrlPatternInternal;

/// <summary>The groups of a component that matches an input.</summary>
/// <remarks>The default value is the match of a component without group.</remarks>
internal readonly struct UrlPatternComponentMatch
{
    private readonly Match? _match;
    private readonly string? _input;
    private readonly int[]? _captures;

    public UrlPatternComponentMatch(Match match)
    {
        _match = match;
    }

    /// <summary>Initializes a new instance of the <see cref="UrlPatternComponentMatch"/> struct.</summary>
    /// <param name="input">The component value.</param>
    /// <param name="captures">The start and the end of each group, or -1 for a group that does not participate in the match.</param>
    public UrlPatternComponentMatch(string input, int[] captures)
    {
        _input = input;
        _captures = captures;
    }

    /// <summary>Gets the value of a group.</summary>
    /// <param name="index">The zero-based index of the group.</param>
    /// <returns>The value, or <see langword="null"/> if the group does not participate in the match.</returns>
    public string? GetGroup(int index)
    {
        if (_captures is not null)
            return _captures[2 * index] < 0 ? null : _input![_captures[2 * index].._captures[(2 * index) + 1]];

        // The group 0 of a regular expression is the full match
        return _match?.Groups[index + 1] is { Success: true } group ? group.Value : null;
    }
}
