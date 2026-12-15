namespace Meziantou.Framework.Globalization;

/// <summary>The categories of the ranges of a language, by the categories of their start and end.</summary>
internal sealed class PluralRanges
{
    private const int CategoryCount = 6;

    private readonly PluralCategory?[] _results = new PluralCategory?[CategoryCount * CategoryCount];

    /// <param name="ranges">The ranges: <c>start end result|...</c>, such as <c>one other other</c>.</param>
    public PluralRanges(string ranges)
    {
        foreach (var range in ranges.Split('|'))
        {
            var parts = range.Split(' ');
            _results[((int)PluralRuleSet.ParseCategory(parts[0]) * CategoryCount) + (int)PluralRuleSet.ParseCategory(parts[1])] = PluralRuleSet.ParseCategory(parts[2]);
        }
    }

    public bool TryGet(PluralCategory start, PluralCategory end, out PluralCategory result)
    {
        // The values that are not in the enumeration have no data
        var category = (uint)start < CategoryCount && (uint)end < CategoryCount ? _results[((int)start * CategoryCount) + (int)end] : null;
        result = category.GetValueOrDefault();
        return category.HasValue;
    }
}
