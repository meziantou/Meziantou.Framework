using System.Text.RegularExpressions;

namespace Meziantou.Framework.SyntaxHighlighting.Engine;

/// <summary>
/// Answers "does a parameter list start at this <c>(</c>", as <c>\(.*\)\s*[-=]&gt;</c> does, without reading the line again from
/// each parenthesis.
/// </summary>
/// <remarks>
/// A parameter list goes up to any <c>)</c> of its line that an arrow follows. That <c>)</c>, or the end of the line when there is
/// none, can be far away, and a line can have many parentheses: a pattern that reads the text up to there from each of them is
/// quadratic. The parentheses are looked for from the start to the end of the input, so the last results are kept.
/// </remarks>
internal sealed partial class CoffeeScriptParametersIndex(string input)
{
    private LastSearch _closing;
    private LastSearch _lineEnd;

    /// <param name="index">The index of a <c>(</c>.</param>
    public bool IsParameterList(int index)
    {
        var closing = _closing.Find(input, index + 1, ClosingBeforeArrow());
        if (closing < 0)
            return false;

        var lineEnd = _lineEnd.Find(input, index + 1, "\n");
        return lineEnd < 0 || closing < lineEnd;
    }

    [GeneratedRegex(@"\)\s*[-=]>", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: -1)]
    private static partial Regex ClosingBeforeArrow();
}
