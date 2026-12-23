using System.Globalization;

namespace Meziantou.Framework.Globalization;

/// <summary>
/// The plural rules of a language, from the Unicode CLDR. They select the <see cref="PluralCategory"/> of a number, which tells the form of the text to display with it.
/// The instances are immutable and thread-safe.
/// </summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Globalization.PluralRules.Tests/PluralRulesTests.cs" ref:region="PluralRules_Usage" ref:dedent="true">
/// var rules = PluralRules.Get("pl");
///
/// // "1 plik", "3 pliki", "5 plików", "22 pliki"
/// Assert.Equal(PluralCategory.One, rules.Select(1));
/// Assert.Equal(PluralCategory.Few, rules.Select(3));
/// Assert.Equal(PluralCategory.Many, rules.Select(5));
/// Assert.Equal(PluralCategory.Few, rules.Select(22));
/// </code>
/// </example>
public sealed class PluralRules
{
    private readonly PluralRuleSet _ruleSet;
    private readonly PluralRanges? _ranges;

    internal PluralRules(string locale, PluralRuleType type, PluralRuleSet ruleSet, PluralRanges? ranges)
    {
        Locale = locale;
        Type = type;
        _ruleSet = ruleSet;
        _ranges = ranges;
    }

    /// <summary>Gets the version of the Unicode CLDR the rules come from.</summary>
    public static string CldrVersion => PluralRulesData.CldrVersion;

    /// <summary>
    /// Gets the name of the rules in the CLDR: a language (<c>fr</c>), or a locale when it has its own rules (<c>pt-PT</c>).
    /// It is <c>und</c> when the language is unknown.
    /// </summary>
    public string Locale { get; }

    /// <summary>Gets the kind of the rules.</summary>
    public PluralRuleType Type { get; }

    /// <summary>
    /// Gets the categories of the language, which are the forms to translate, in the order "zero", "one", "two", "few", "many" and "other".
    /// The last one is always <see cref="PluralCategory.Other"/>.
    /// </summary>
    public IReadOnlyList<PluralCategory> Categories => _ruleSet.Categories;

    /// <summary>Gets the rules of a locale.</summary>
    /// <param name="locale">
    /// A BCP 47 language tag, such as <c>fr</c>, <c>pt-PT</c> or <c>zh-Hant-TW</c>. The case is ignored, and <c>_</c> is accepted as a separator.
    /// The last subtags are removed until a locale with rules is found. The deprecated codes have the rules of their replacement (<c>iw</c> has the ones of <c>he</c>).
    /// </param>
    /// <param name="type">The kind of rules.</param>
    /// <returns>The rules of the locale. When the language is unknown, the category of every number is <see cref="PluralCategory.Other"/>.</returns>
    public static PluralRules Get(string locale, PluralRuleType type = PluralRuleType.Cardinal)
    {
        ArgumentNullException.ThrowIfNull(locale);

        return PluralRulesTable.Get(type).Find(locale);
    }

    /// <summary>Gets the rules of a culture.</summary>
    /// <param name="culture">The culture. The invariant culture has no language: the category of every number is <see cref="PluralCategory.Other"/>.</param>
    /// <param name="type">The kind of rules.</param>
    /// <returns>The rules of the culture. When the language is unknown, the category of every number is <see cref="PluralCategory.Other"/>.</returns>
    public static PluralRules Get(CultureInfo culture, PluralRuleType type = PluralRuleType.Cardinal)
    {
        ArgumentNullException.ThrowIfNull(culture);

        return Get(culture.Name, type);
    }

    /// <summary>Gets the category of an integer.</summary>
    /// <param name="value">The number. Its sign is ignored.</param>
    /// <returns>The category of the number.</returns>
    public PluralCategory Select(long value) => Select(PluralOperands.Create(value));

    /// <summary>
    /// Gets the category of a decimal number. The trailing zeros of the number count, so round it to the digits you display:
    /// in English, <c>1m</c> is <see cref="PluralCategory.One"/> ("1 day") and <c>1.0m</c> is <see cref="PluralCategory.Other"/> ("1.0 days").
    /// </summary>
    /// <param name="value">The number. Its sign is ignored.</param>
    /// <returns>The category of the number.</returns>
    public PluralCategory Select(decimal value) => Select(PluralOperands.Create(value));

    /// <summary>Gets the category of a number from its operands, such as the ones of its displayed text (<see cref="PluralOperands.Parse"/>).</summary>
    /// <param name="operands">The operands of the number.</param>
    /// <returns>The category of the number.</returns>
    public PluralCategory Select(in PluralOperands operands) => _ruleSet.Select(operands);

    /// <summary>
    /// Gets the category of a range, such as "1–3 days", from the categories of its two numbers.
    /// When the CLDR has no data for the range, it is the category of the end, as the Unicode standard (UTS #35) specifies.
    /// </summary>
    /// <param name="start">The category of the first number.</param>
    /// <param name="end">The category of the last number.</param>
    /// <returns>The category of the range.</returns>
    public PluralCategory SelectRange(PluralCategory start, PluralCategory end) => TrySelectRange(start, end, out var result) ? result : end;

    /// <summary>Tries to get the category of a range from the data of the CLDR, to choose another category than the one of the end when there is none.</summary>
    /// <param name="start">The category of the first number.</param>
    /// <param name="end">The category of the last number.</param>
    /// <param name="result">The category of the range, or <see cref="PluralCategory.Other"/> when the CLDR has no data for it.</param>
    /// <returns><see langword="true"/> when the CLDR has data for the range; otherwise, <see langword="false"/>.</returns>
    public bool TrySelectRange(PluralCategory start, PluralCategory end, out PluralCategory result)
    {
        if (_ranges is not null)
            return _ranges.TryGet(start, end, out result);

        result = PluralCategory.Other;
        return false;
    }
}
