using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Meziantou.Framework.SyntaxHighlighting.Engine;

/// <summary>The last search of a text or of a pattern: its result is also the one of a search that starts between its start and its result.</summary>
[StructLayout(LayoutKind.Auto)]
internal struct LastSearch
{
    private bool _hasResult;
    private int _from;
    private int _index;

    public int Find(string input, int from, string text)
    {
        if (!IsKnown(from))
        {
            Set(from, from < input.Length ? input.IndexOf(text, from, StringComparison.Ordinal) : -1);
        }

        return _index;
    }

    public int Find(string input, int from, Regex pattern)
    {
        if (!IsKnown(from))
        {
            var index = -1;
            if (from < input.Length)
            {
                foreach (var match in pattern.EnumerateMatches(input, from))
                {
                    index = match.Index;
                    break;
                }
            }

            Set(from, index);
        }

        return _index;
    }

    private readonly bool IsKnown(int from) => _hasResult && from >= _from && (_index < 0 || _index >= from);

    private void Set(int from, int index)
    {
        _hasResult = true;
        _from = from;
        _index = index;
    }
}
