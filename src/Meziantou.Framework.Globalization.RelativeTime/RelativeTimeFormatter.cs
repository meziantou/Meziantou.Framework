using System.Collections.Concurrent;
using System.Globalization;
using Meziantou.Framework.Globalization.Cldr;

namespace Meziantou.Framework.Globalization;

/// <summary>
/// Formats relative times in a locale ("in 3 days", "yesterday", "il y a 2 heures"), as <c>Intl.RelativeTimeFormat</c> does, with the data of the
/// Unicode CLDR: the number, the name of the unit in the plural form of the number, and the words of the tense. The formatter does not compute the
/// difference between two dates: it formats the number of units it receives. The instances are immutable and thread-safe.
/// </summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Globalization.RelativeTime.Tests/RelativeTimeFormatterTests.cs" ref:region="RelativeTimeFormatter_Usage" ref:dedent="true">
/// var formatter = RelativeTimeFormatter.Get("en");
/// Assert.Equal("in 3 days", formatter.Format(3, RelativeTimeUnit.Day));
/// Assert.Equal("1 day ago", formatter.Format(-1, RelativeTimeUnit.Day));
///
/// var words = RelativeTimeFormatter.Get("fr", numeric: RelativeTimeNumeric.Auto);
/// Assert.Equal("hier", words.Format(-1, RelativeTimeUnit.Day));
/// Assert.Equal("il y a 2 heures", words.Format(-2, RelativeTimeUnit.Hour));
/// </code>
/// </example>
public sealed class RelativeTimeFormatter
{
    private static readonly ConcurrentDictionary<(string Locale, string NumberingSystem, RelativeTimeStyle Style, RelativeTimeNumeric Numeric), RelativeTimeFormatter> Cache = new();

    private static readonly string[] UnitNames = ["second", "minute", "hour", "day", "week", "month", "quarter", "year"];

    private readonly RelativeTimeFormatRecord _record;

    private RelativeTimeFormatter(NumberFormatRecord numberFormat, RelativeTimeStyle style, RelativeTimeNumeric numeric)
    {
        // The default number format of Intl.RelativeTimeFormat: 0 to 3 fraction digits
        numberFormat.Digits = DigitOptions.Create(minimumIntegerDigits: 1, minimumFractionDigits: null, maximumFractionDigits: null, minimumSignificantDigits: null, maximumSignificantDigits: null, mnfdDefault: 0, mxfdDefault: 3, compact: false);
        _record = new RelativeTimeFormatRecord
        {
            DataLocale = numberFormat.DataLocale,
            Style = style switch
            {
                RelativeTimeStyle.Short => "short",
                RelativeTimeStyle.Narrow => "narrow",
                _ => "long",
            },
            Numeric = numeric is RelativeTimeNumeric.Auto ? "auto" : "always",
            NumberFormat = numberFormat,
        };

        Style = style;
        Numeric = numeric;
    }

    /// <summary>Gets the version of the Unicode CLDR the data comes from.</summary>
    public static string CldrVersion => CldrPackageData.CldrVersion;

    /// <summary>
    /// Gets the name of the locale whose data is used, in the CLDR (<c>fr</c>, <c>en-001</c>, <c>zh-Hant</c>). It is <c>und</c> (the root) when
    /// no locale matches.
    /// </summary>
    public string Locale => _record.NumberFormat.Locale;

    /// <summary>Gets the numbering system of the digits: <c>latn</c> (0-9), <c>arab</c>... It is the default system of the locale, or the <c>nu</c> keyword of the language tag.</summary>
    public string NumberingSystem => _record.NumberFormat.NumberingSystem;

    /// <summary>Gets the length of the relative times.</summary>
    public RelativeTimeStyle Style { get; }

    /// <summary>Gets whether the relative times are always written with a number.</summary>
    public RelativeTimeNumeric Numeric { get; }

    /// <summary>Gets the formatter of a locale.</summary>
    /// <param name="locale">
    /// A BCP 47 language tag, such as <c>fr</c>, <c>en-AU</c> or <c>ar-EG-u-nu-latn</c>. The case is ignored, and <c>_</c> is accepted as a separator.
    /// The data comes from the locale or its nearest parent in the CLDR. The <c>nu</c> keyword of the Unicode extension selects the numbering system.
    /// </param>
    /// <param name="style">The length of the relative times.</param>
    /// <param name="numeric">Whether the relative times are always written with a number.</param>
    /// <returns>The formatter. When no locale matches, it uses the data of the root.</returns>
    public static RelativeTimeFormatter Get(string locale, RelativeTimeStyle style = RelativeTimeStyle.Long, RelativeTimeNumeric numeric = RelativeTimeNumeric.Always)
    {
        ArgumentNullException.ThrowIfNull(locale);
        if (style is not (RelativeTimeStyle.Long or RelativeTimeStyle.Short or RelativeTimeStyle.Narrow))
            throw new ArgumentOutOfRangeException(nameof(style), style, "The style is not valid.");

        if (numeric is not (RelativeTimeNumeric.Always or RelativeTimeNumeric.Auto))
            throw new ArgumentOutOfRangeException(nameof(numeric), numeric, "The value is not valid.");

        var numberFormat = PackageNumberFormat.Create(locale);
        return Cache.GetOrAdd((numberFormat.Locale, numberFormat.NumberingSystem, style, numeric), static (key, numberFormat) => new RelativeTimeFormatter(numberFormat, key.Style, key.Numeric), numberFormat);
    }

    /// <summary>Gets the formatter of a culture.</summary>
    /// <param name="culture">The culture. The invariant culture has no language: the formatter uses the data of the root.</param>
    /// <param name="style">The length of the relative times.</param>
    /// <param name="numeric">Whether the relative times are always written with a number.</param>
    /// <returns>The formatter.</returns>
    public static RelativeTimeFormatter Get(CultureInfo culture, RelativeTimeStyle style = RelativeTimeStyle.Long, RelativeTimeNumeric numeric = RelativeTimeNumeric.Always)
    {
        ArgumentNullException.ThrowIfNull(culture);

        return Get(culture.Name, style, numeric);
    }

    /// <summary>Formats a relative time.</summary>
    /// <param name="value">The number of units: negative in the past ("3 days ago"), positive or zero in the future ("in 3 days"). -0 is in the past.</param>
    /// <param name="unit">The unit.</param>
    /// <returns>The text of the relative time.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is not finite, or <paramref name="unit"/> is not valid.</exception>
    public string Format(double value, RelativeTimeUnit unit)
    {
        if (!double.IsFinite(value))
            throw new ArgumentOutOfRangeException(nameof(value), value, "The value must be a finite number.");

        if ((uint)unit >= (uint)UnitNames.Length)
            throw new ArgumentOutOfRangeException(nameof(unit), unit, "The unit is not valid.");

        var builder = new StringBuilder();
        foreach (var part in RelativeTimeFormatting.PartitionRelativeTimePattern(_record, value, UnitNames[(int)unit]))
        {
            builder.Append(part.Value);
        }

        return builder.ToString();
    }
}
