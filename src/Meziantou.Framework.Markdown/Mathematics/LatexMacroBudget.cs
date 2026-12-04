namespace Meziantou.Framework.Markdown.Mathematics;

/// <summary>
/// The macro expansions of the formulas of a document. The limits are for the whole document: a document of many formulas that
/// each stay under a limit per formula would write an output that is not linear in the size of the document.
/// </summary>
internal sealed class LatexMacroBudget
{
    public const int MaximumExpansions = 1000;

    // The characters of the tokens that the macros expand to: the size of the output depends on them. Macros that double their
    // argument are exponential, even with few expansions.
    public const int MaximumExpandedLength = 65_536;

    private int _expansions;
    private long _expandedLength;

    public bool IsExhausted => _expansions > MaximumExpansions || _expandedLength > MaximumExpandedLength;

    /// <summary>Counts an expansion to <paramref name="length"/> characters, and returns whether it is within the limits.</summary>
    public bool TryAdd(int length)
    {
        _expansions++;
        _expandedLength += length;
        return !IsExhausted;
    }
}
