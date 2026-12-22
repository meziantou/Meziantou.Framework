namespace Meziantou.Framework.Json.Internals;

/// <summary>What one construct of an I-Regexp matches: <c>.</c>, a character class, a category or a supplementary character.</summary>
/// <param name="ranges">The scalar values, sorted, without overlaps or surrogates.</param>
/// <param name="categories">A bit mask of <see cref="System.Globalization.UnicodeCategory"/> values.</param>
/// <param name="isNegated">Whether the set holds the scalar values that are neither in <paramref name="ranges"/> nor in <paramref name="categories"/>.</param>
internal sealed class IRegexpCharSet(List<IRegexpTranslator.ScalarRange> ranges, int categories, bool isNegated)
{
    public List<IRegexpTranslator.ScalarRange> Ranges { get; } = ranges;

    public int Categories { get; } = categories;

    public bool IsNegated { get; } = isNegated;
}
