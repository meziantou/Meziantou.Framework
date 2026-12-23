using System.Globalization;
using Meziantou.Framework.Globalization.Cldr;

namespace Meziantou.Framework.Globalization;

/// <summary>
/// Formats numbers in the compact notation of a locale ("1.2K", "3.4 million", "1,2 Mio."), with the data of the Unicode CLDR.
/// The instances are immutable and thread-safe.
/// </summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Globalization.Units.Tests/CompactNumberFormatterTests.cs" ref:region="CompactNumberFormatter_Usage" ref:dedent="true">
/// var formatter = CompactNumberFormatter.Get("en");
/// Assert.Equal("1.2K", formatter.Format(1234));
/// Assert.Equal("15M", formatter.Format(15_300_000));
///
/// var german = CompactNumberFormatter.Get("de", CompactDisplay.Long);
/// Assert.Equal("1,2 Millionen", german.Format(1_234_567));
/// </code>
/// </example>
public sealed class CompactNumberFormatter
{
    private static readonly BoundedCache<(string Locale, string NumberingSystem, CompactDisplay Display, NumberDigits? Digits), CompactNumberFormatter> Cache = new(CldrPackageData.CacheCapacity);

    private readonly NumberFormatRecord _record;

    private CompactNumberFormatter(NumberFormatRecord record, CompactDisplay display, NumberDigits? digits)
    {
        record.Notation = "compact";
        record.CompactDisplay = display is CompactDisplay.Long ? "long" : "short";
        record.UseGrouping = "min2";
        record.Digits = (digits ?? DefaultDigits).ToDigitOptions(mnfdDefault: 0, mxfdDefault: 3, compact: true);
        _record = record;
        Display = display;
        Digits = digits;
    }

    private static NumberDigits DefaultDigits { get; } = new();

    /// <summary>Gets the version of the Unicode CLDR the data comes from.</summary>
    public static string CldrVersion => CldrPackageData.CldrVersion;

    /// <summary>
    /// Gets the name of the locale whose data is used, in the CLDR (<c>fr</c>, <c>en-001</c>, <c>zh-Hant</c>). It is <c>und</c> (the root) when
    /// no locale matches.
    /// </summary>
    public string Locale => _record.Locale;

    /// <summary>Gets the numbering system of the digits: <c>latn</c> (0-9), <c>arab</c>... It is the default system of the locale, or the <c>nu</c> keyword of the language tag.</summary>
    public string NumberingSystem => _record.NumberingSystem;

    /// <summary>Gets the length of the magnitudes.</summary>
    public CompactDisplay Display { get; }

    /// <summary>Gets the digits of the numbers, or <see langword="null"/> for the default ones: 2 significant digits, and every digit of the integers below 100.</summary>
    public NumberDigits? Digits { get; }

    /// <summary>Gets the formatter of a locale.</summary>
    /// <param name="locale">
    /// A BCP 47 language tag, such as <c>fr</c>, <c>en-AU</c> or <c>ar-EG-u-nu-latn</c>. The case is ignored, and <c>_</c> is accepted as a separator.
    /// The data comes from the locale or its nearest parent in the CLDR. The <c>nu</c> keyword of the Unicode extension selects the numbering system.
    /// </param>
    /// <param name="display">The length of the magnitudes.</param>
    /// <param name="digits">The digits of the numbers, or <see langword="null"/> for the default ones.</param>
    /// <returns>The formatter. When no locale matches, it uses the data of the root.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A value of <paramref name="digits"/> is out of its range.</exception>
    public static CompactNumberFormatter Get(string locale, CompactDisplay display = CompactDisplay.Short, NumberDigits? digits = null)
    {
        ArgumentNullException.ThrowIfNull(locale);
        if (display is not (CompactDisplay.Short or CompactDisplay.Long))
            throw new ArgumentOutOfRangeException(nameof(display), display, "The display is not valid.");

        var numberLocale = PackageNumberFormat.GetLocale(locale);
        var key = (numberLocale.Name, numberLocale.NumberingSystem, display, digits);
        return Cache.TryGetValue(key, out var formatter) ? formatter : Cache.GetOrAdd(key, new CompactNumberFormatter(PackageNumberFormat.CreateRecord(numberLocale), display, digits));
    }

    /// <summary>Gets the formatter of a culture.</summary>
    /// <param name="culture">The culture. The invariant culture has no language: the formatter uses the data of the root.</param>
    /// <param name="display">The length of the magnitudes.</param>
    /// <param name="digits">The digits of the numbers, or <see langword="null"/> for the default ones.</param>
    /// <returns>The formatter.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A value of <paramref name="digits"/> is out of its range.</exception>
    public static CompactNumberFormatter Get(CultureInfo culture, CompactDisplay display = CompactDisplay.Short, NumberDigits? digits = null)
    {
        ArgumentNullException.ThrowIfNull(culture);

        return Get(culture.Name, display, digits);
    }

    /// <summary>Formats a number.</summary>
    /// <param name="value">The number.</param>
    /// <returns>The text of the number.</returns>
    public string Format(long value) => PackageNumberFormat.Format(_record, IntlDecimal.FromBigInteger(value));

    /// <summary>Formats a number.</summary>
    /// <param name="value">The number. Its shortest decimal representation is formatted: 0.1 is 0.1, not 0.1000000000000000055511151231257827.</param>
    /// <returns>The text of the number.</returns>
    public string Format(double value) => PackageNumberFormat.Format(_record, IntlDecimal.FromNumber(value));

    /// <summary>Formats a number.</summary>
    /// <param name="value">The number.</param>
    /// <returns>The text of the number.</returns>
    public string Format(decimal value) => PackageNumberFormat.Format(_record, PackageNumberFormat.ToIntlDecimal(value));
}
