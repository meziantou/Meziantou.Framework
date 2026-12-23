using System.Globalization;
using Meziantou.Framework.Globalization.Cldr;

namespace Meziantou.Framework.Globalization;

/// <summary>
/// Formats durations in a locale ("1 hr, 30 min", "1 heure et 30 minutes", "1:30:00"), as <c>Intl.DurationFormat</c> does, with the data of the
/// Unicode CLDR. The units whose value is zero are omitted, except the hours, minutes and seconds of the <see cref="DurationStyle.Digital"/> style.
/// The instances are immutable and thread-safe.
/// </summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Globalization.Units.Tests/DurationFormatterTests.cs" ref:region="DurationFormatter_Usage" ref:dedent="true">
/// var duration = new TimeSpan(hours: 1, minutes: 30, seconds: 0);
/// Assert.Equal("1 hr, 30 min", DurationFormatter.Get("en").Format(duration));
/// Assert.Equal("1 hour, 30 minutes", DurationFormatter.Get("en", DurationStyle.Long).Format(duration));
/// Assert.Equal("1:30:00", DurationFormatter.Get("en", DurationStyle.Digital).Format(duration));
/// </code>
/// </example>
public sealed class DurationFormatter
{
    private static readonly BoundedCache<(string Locale, string NumberingSystem, DurationStyle Style, int? FractionalDigits), DurationFormatter> Cache = new(CldrPackageData.CacheCapacity);

    private readonly Slots _record;

    private DurationFormatter(CldrLocale locale, string numberingSystem, DurationStyle style, int? fractionalDigits)
    {
        _record = new Slots(locale)
        {
            Locale = locale.Name,
            NumberingSystem = numberingSystem,
            Style = style switch
            {
                DurationStyle.Long => "long",
                DurationStyle.Narrow => "narrow",
                DurationStyle.Digital => "digital",
                _ => "short",
            },
            FractionalDigits = fractionalDigits,
        };

        var timeSeparator = locale.GetNumberSymbols(numberingSystem).TimeSeparator;
        if (timeSeparator.Length == 0)
        {
            timeSeparator = ":";
        }

        _record.HourMinuteSeparator = timeSeparator;
        _record.MinuteSecondSeparator = timeSeparator;
        SetDefaultUnitOptions(_record);
        Style = style;
        FractionalDigits = fractionalDigits;
    }

    /// <summary>Gets the version of the Unicode CLDR the data comes from.</summary>
    public static string CldrVersion => CldrPackageData.CldrVersion;

    /// <summary>
    /// Gets the name of the locale whose data is used, in the CLDR (<c>fr</c>, <c>en-001</c>, <c>zh-Hant</c>). It is <c>und</c> (the root) when
    /// no locale matches.
    /// </summary>
    public string Locale => _record.Locale;

    /// <summary>Gets the numbering system of the digits: <c>latn</c> (0-9), <c>arab</c>... It is the default system of the locale, or the <c>nu</c> keyword of the language tag.</summary>
    public string NumberingSystem => _record.NumberingSystem;

    /// <summary>Gets the style of the durations.</summary>
    public DurationStyle Style { get; }

    /// <summary>Gets the number of fraction digits of the seconds, or <see langword="null"/> to display the fraction without its trailing zeros.</summary>
    public int? FractionalDigits { get; }

    /// <summary>Gets the formatter of a locale.</summary>
    /// <param name="locale">
    /// A BCP 47 language tag, such as <c>fr</c>, <c>en-AU</c> or <c>ar-EG-u-nu-latn</c>. The case is ignored, and <c>_</c> is accepted as a separator.
    /// The data comes from the locale or its nearest parent in the CLDR. The <c>nu</c> keyword of the Unicode extension selects the numbering system.
    /// </param>
    /// <param name="style">The style of the durations.</param>
    /// <param name="fractionalDigits">
    /// The number of fraction digits of the seconds in the <see cref="DurationStyle.Digital"/> style, from 0 to 9 (truncated), or <see langword="null"/> to display the
    /// fraction without its trailing zeros.
    /// </param>
    /// <returns>The formatter. When no locale matches, it uses the data of the root.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="fractionalDigits"/> is not between 0 and 9.</exception>
    public static DurationFormatter Get(string locale, DurationStyle style = DurationStyle.Short, int? fractionalDigits = null)
    {
        ArgumentNullException.ThrowIfNull(locale);
        if (style is not (DurationStyle.Short or DurationStyle.Long or DurationStyle.Narrow or DurationStyle.Digital))
            throw new ArgumentOutOfRangeException(nameof(style), style, "The style is not valid.");

        if (fractionalDigits is < 0 or > 9)
            throw new ArgumentOutOfRangeException(nameof(fractionalDigits), fractionalDigits, "The number of fraction digits must be between 0 and 9.");

        var numberLocale = PackageNumberFormat.GetLocale(locale);
        var key = (numberLocale.Name, numberLocale.NumberingSystem, style, fractionalDigits);
        return Cache.TryGetValue(key, out var formatter) ? formatter : Cache.GetOrAdd(key, new DurationFormatter(numberLocale.DataLocale, numberLocale.NumberingSystem, style, fractionalDigits));
    }

    /// <summary>Gets the formatter of a culture.</summary>
    /// <param name="culture">The culture. The invariant culture has no language: the formatter uses the data of the root.</param>
    /// <param name="style">The style of the durations.</param>
    /// <param name="fractionalDigits">The number of fraction digits of the seconds in the <see cref="DurationStyle.Digital"/> style, from 0 to 9, or <see langword="null"/>.</param>
    /// <returns>The formatter.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="fractionalDigits"/> is not between 0 and 9.</exception>
    public static DurationFormatter Get(CultureInfo culture, DurationStyle style = DurationStyle.Short, int? fractionalDigits = null)
    {
        ArgumentNullException.ThrowIfNull(culture);

        return Get(culture.Name, style, fractionalDigits);
    }

    /// <summary>Formats a duration: its days, hours, minutes, seconds, milliseconds, microseconds and nanoseconds.</summary>
    /// <param name="value">The duration. A negative duration has a minus sign before its first unit.</param>
    /// <returns>The text of the duration; an empty string for a zero duration, except in the <see cref="DurationStyle.Digital"/> style.</returns>
    public string Format(TimeSpan value)
    {
        double[] fields =
        [
            0,
            0,
            0,
            value.Days,
            value.Hours,
            value.Minutes,
            value.Seconds,
            value.Milliseconds,
            value.Microseconds,
            value.Nanoseconds,
        ];

        var builder = new StringBuilder();
        foreach (var part in DurationFormatting.PartitionDurationFormatPattern(_record, fields))
        {
            builder.Append(part.Value);
        }

        return builder.ToString();
    }

    // GetDurationUnitOptions without options: the units of the style, and the digital style shows the hours, minutes and
    // seconds as a clock (the minutes and the seconds on two digits) with the fraction of the seconds
    private static void SetDefaultUnitOptions(Slots record)
    {
        var baseStyle = record.Style;
        var prevStyle = "";
        for (var i = 0; i < DurationFormatting.Units.Length; i++)
        {
            string style;
            var display = "auto";
            if (baseStyle is "digital")
            {
                style = i < DurationFormatting.Hours ? "short" : "numeric";
                if (i is DurationFormatting.Hours or DurationFormatting.Minutes or DurationFormatting.Seconds)
                {
                    display = "always";
                }
            }
            else
            {
                style = baseStyle;
            }

            if (style is "numeric" && i >= DurationFormatting.Milliseconds)
            {
                style = "fractional";
                display = "auto";
            }

            if (i is DurationFormatting.Minutes or DurationFormatting.Seconds && prevStyle is "numeric" or "2-digit")
            {
                style = "2-digit";
            }

            record.UnitOptions[i] = new DurationUnitOptions(style, display);
            if (i is >= DurationFormatting.Hours and <= 8)
            {
                prevStyle = style;
            }
        }
    }

    private sealed class Slots(CldrLocale dataLocale) : DurationFormatRecord
    {
        protected override NumberFormatRecord CreateNumberFormat(DurationNumberFormatOptions options)
        {
            var digits = DigitOptions.Create(
                minimumIntegerDigits: options.TwoDigits ? 2 : 1,
                minimumFractionDigits: options.Fractional ? FractionalDigits ?? 0 : null,
                maximumFractionDigits: options.Fractional ? FractionalDigits ?? 9 : null,
                minimumSignificantDigits: null,
                maximumSignificantDigits: null,
                mnfdDefault: 0,
                mxfdDefault: 3,
                compact: false);
            if (options.Fractional)
            {
                digits.RoundingMode = "trunc";
            }

            var record = new NumberFormatRecord(static () => CldrPackageData.Supplemental)
            {
                Locale = Locale,
                DataLocale = dataLocale,
                NumberingSystem = NumberingSystem,
                Digits = digits,
                SignDisplay = options.HideSign ? "never" : "auto",
            };

            if (options.Unit is null)
            {
                record.UseGrouping = null;
            }
            else
            {
                record.Style = "unit";
                record.Unit = options.Unit;
                record.UnitDisplay = options.UnitDisplay;
            }

            return record;
        }

        protected override ListPatterns CreateListPatterns(string style) => new(dataLocale, "unit", style);
    }
}
