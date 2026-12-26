using System.Globalization;
using Meziantou.Framework.Globalization.Cldr;

namespace Meziantou.Framework.Globalization;

/// <summary>
/// Formats measures in a locale ("42.5 km/h", "3 kilograms", "3 kilogrammes"), with the data of the Unicode CLDR: the number, the name of the unit in
/// the plural form of the number, and their order. The instances are immutable and thread-safe.
/// </summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Globalization.Units.Tests/UnitFormatterTests.cs" ref:region="UnitFormatter_Usage" ref:dedent="true">
/// var speed = UnitFormatter.Get("en", "kilometer-per-hour");
/// Assert.Equal("42.5 km/h", speed.Format(42.5));
///
/// var weight = UnitFormatter.Get("fr", "kilogram", UnitDisplay.Long);
/// Assert.Equal("1\u00A0kilogramme", weight.Format(1)); // a no-break space
/// Assert.Equal("3\u00A0kilogrammes", weight.Format(3));
/// </code>
/// </example>
public sealed class UnitFormatter
{
    private static readonly BoundedCache<(string Locale, string NumberingSystem, string Unit, UnitDisplay Display, NumberDigits? Digits), UnitFormatter> Cache = new(CldrPackageData.CacheCapacity);

    private readonly NumberFormatRecord _record;

    private UnitFormatter(NumberFormatRecord record, string unit, UnitDisplay display, NumberDigits? digits)
    {
        record.Style = "unit";
        record.Unit = unit;
        record.UnitDisplay = GetDisplayName(display);
        record.Digits = (digits ?? DefaultDigits).ToDigitOptions(mnfdDefault: 0, mxfdDefault: 3, compact: false);
        _record = record;
        Unit = unit;
        Display = display;
        Digits = digits;
    }

    private static NumberDigits DefaultDigits { get; } = new();

    /// <summary>Gets the version of the Unicode CLDR the data comes from.</summary>
    public static string CldrVersion => CldrPackageData.CldrVersion;

    /// <summary>
    /// Gets the units: <c>kilometer</c>, <c>hour</c>, <c>byte</c>, <c>celsius</c>... Two of them joined by <c>-per-</c> are a unit too
    /// (<c>kilometer-per-hour</c>).
    /// </summary>
    public static IReadOnlyList<string> SupportedUnits { get; } = Array.AsReadOnly(UnitIdentifiers.SanctionedUnits);

    /// <summary>
    /// Gets the name of the locale whose data is used, in the CLDR (<c>fr</c>, <c>en-001</c>, <c>zh-Hant</c>). It is <c>und</c> (the root) when
    /// no locale matches.
    /// </summary>
    public string Locale => _record.Locale;

    /// <summary>Gets the numbering system of the digits: <c>latn</c> (0-9), <c>arab</c>... It is the default system of the locale, or the <c>nu</c> keyword of the language tag.</summary>
    public string NumberingSystem => _record.NumberingSystem;

    /// <summary>Gets the unit.</summary>
    public string Unit { get; }

    /// <summary>Gets the length of the name of the unit.</summary>
    public UnitDisplay Display { get; }

    /// <summary>Gets the digits of the numbers, or <see langword="null"/> for the default ones: 0 to 3 fraction digits.</summary>
    public NumberDigits? Digits { get; }

    /// <summary>Gets the formatter of a unit in a locale.</summary>
    /// <param name="locale">
    /// A BCP 47 language tag, such as <c>fr</c>, <c>en-AU</c> or <c>ar-EG-u-nu-latn</c>. The case is ignored, and <c>_</c> is accepted as a separator.
    /// The data comes from the locale or its nearest parent in the CLDR. The <c>nu</c> keyword of the Unicode extension selects the numbering system.
    /// </param>
    /// <param name="unit">A unit of <see cref="SupportedUnits"/>, or two of them joined by <c>-per-</c>. The case is ignored.</param>
    /// <param name="display">The length of the name of the unit.</param>
    /// <param name="digits">The digits of the numbers, or <see langword="null"/> for the default ones: 0 to 3 fraction digits.</param>
    /// <returns>The formatter. When no locale matches, it uses the data of the root.</returns>
    /// <exception cref="ArgumentException"><paramref name="unit"/> is not a supported unit.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A value of <paramref name="digits"/> is out of its range.</exception>
    public static UnitFormatter Get(string locale, string unit, UnitDisplay display = UnitDisplay.Short, NumberDigits? digits = null)
    {
        ArgumentNullException.ThrowIfNull(locale);
        ArgumentNullException.ThrowIfNull(unit);
        if (display is not (UnitDisplay.Short or UnitDisplay.Long or UnitDisplay.Narrow))
            throw new ArgumentOutOfRangeException(nameof(display), display, "The display is not valid.");

        // A formatter of the cache has a supported unit
        var unitId = unit.ToLowerInvariant();
        var numberLocale = PackageNumberFormat.GetLocale(locale);
        var key = (numberLocale.Name, numberLocale.NumberingSystem, unitId, display, digits);
        if (Cache.TryGetValue(key, out var formatter))
            return formatter;

        if (!UnitIdentifiers.IsWellFormedUnitIdentifier(unitId))
            throw new ArgumentException("The unit is not supported: " + unit, nameof(unit));

        return Cache.GetOrAdd(key, new UnitFormatter(PackageNumberFormat.CreateRecord(numberLocale), unitId, display, digits));
    }

    /// <summary>Gets the formatter of a unit in a culture.</summary>
    /// <param name="culture">The culture. The invariant culture has no language: the formatter uses the data of the root.</param>
    /// <param name="unit">A unit of <see cref="SupportedUnits"/>, or two of them joined by <c>-per-</c>. The case is ignored.</param>
    /// <param name="display">The length of the name of the unit.</param>
    /// <param name="digits">The digits of the numbers, or <see langword="null"/> for the default ones: 0 to 3 fraction digits.</param>
    /// <returns>The formatter.</returns>
    /// <exception cref="ArgumentException"><paramref name="unit"/> is not a supported unit.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A value of <paramref name="digits"/> is out of its range.</exception>
    public static UnitFormatter Get(CultureInfo culture, string unit, UnitDisplay display = UnitDisplay.Short, NumberDigits? digits = null)
    {
        ArgumentNullException.ThrowIfNull(culture);

        return Get(culture.Name, unit, display, digits);
    }

    /// <summary>Formats a measure.</summary>
    /// <param name="value">The number.</param>
    /// <returns>The text of the measure.</returns>
    public string Format(long value) => PackageNumberFormat.Format(_record, IntlDecimal.FromBigInteger(value));

    /// <summary>Formats a measure.</summary>
    /// <param name="value">The number. Its shortest decimal representation is formatted: 0.1 is 0.1, not 0.1000000000000000055511151231257827.</param>
    /// <returns>The text of the measure.</returns>
    public string Format(double value) => PackageNumberFormat.Format(_record, IntlDecimal.FromNumber(value));

    /// <summary>Formats a measure.</summary>
    /// <param name="value">The number.</param>
    /// <returns>The text of the measure.</returns>
    public string Format(decimal value) => PackageNumberFormat.Format(_record, PackageNumberFormat.ToIntlDecimal(value));

    /// <summary>Formats a range of measures ("3–5 km"): the unit is written once when the locale allows it.</summary>
    /// <param name="start">The start of the range.</param>
    /// <param name="end">The end of the range.</param>
    /// <returns>The text of the range.</returns>
    public string FormatRange(long start, long end) => PackageNumberFormat.FormatRange(_record, IntlDecimal.FromBigInteger(start), IntlDecimal.FromBigInteger(end));

    /// <summary>Formats a range of measures ("3–5 km"): the unit is written once when the locale allows it.</summary>
    /// <param name="start">The start of the range.</param>
    /// <param name="end">The end of the range.</param>
    /// <returns>The text of the range.</returns>
    /// <exception cref="ArgumentException"><paramref name="start"/> or <paramref name="end"/> is <see cref="double.NaN"/>.</exception>
    public string FormatRange(double start, double end) => PackageNumberFormat.FormatRange(_record, IntlDecimal.FromNumber(start), IntlDecimal.FromNumber(end));

    /// <summary>Formats a range of measures ("3–5 km"): the unit is written once when the locale allows it.</summary>
    /// <param name="start">The start of the range.</param>
    /// <param name="end">The end of the range.</param>
    /// <returns>The text of the range.</returns>
    public string FormatRange(decimal start, decimal end) => PackageNumberFormat.FormatRange(_record, PackageNumberFormat.ToIntlDecimal(start), PackageNumberFormat.ToIntlDecimal(end));

    /// <summary>
    /// Gets the pattern of the unit in a plural form, to give it to code that formats the numbers itself: "{0} km/h". <c>{0}</c> is the place of the number.
    /// The pattern has none when the form has no number, such as the one of 1 and 2 in Arabic.
    /// </summary>
    /// <param name="category">The plural form of the number, from <see cref="PluralRules.Get(string, PluralRuleType)"/> with <see cref="Locale"/>. A form that the language does not have is <see cref="PluralCategory.Other"/>.</param>
    /// <returns>The pattern.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="category"/> is not valid.</exception>
    /// <remarks>
    /// A negative number has its minus sign in the place of the number, except with the symbol of the percent: the place of the sign then depends on the locale
    /// ("-%5" in Turkish), and the pattern is the one of the positive numbers.
    /// </remarks>
    /// <example>
    /// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Globalization.Units.Tests/UnitFormatterTests.cs" ref:region="UnitFormatter_Patterns" ref:dedent="true">
    /// var days = UnitFormatter.Get("ru", "day", UnitDisplay.Long);
    /// Assert.Equal("{0} день", days.GetPattern(PluralCategory.One));
    /// Assert.Equal("{0} дня", days.GetPattern(PluralCategory.Few));
    /// Assert.Equal("{0} дней", days.GetPattern(PluralCategory.Many));
    /// </code>
    /// </example>
    public string GetPattern(PluralCategory category)
    {
        if (category is < PluralCategory.Other or > PluralCategory.Many)
            throw new ArgumentOutOfRangeException(nameof(category), category, "The plural category is not valid.");

        return NumberFormatter.GetUnitDisplayPattern(_record, PluralSelection.GetName(category));
    }

    internal static string GetDisplayName(UnitDisplay display) => display switch
    {
        UnitDisplay.Long => "long",
        UnitDisplay.Narrow => "narrow",
        _ => "short",
    };
}
