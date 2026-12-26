using System.Globalization;
using Meziantou.Framework.Globalization.Cldr;

namespace Meziantou.Framework.Globalization;

/// <summary>
/// Formats relative times in a locale ("in 3 days", "yesterday", "il y a 2 heures"), as <c>Intl.RelativeTimeFormat</c> does, with the data of the
/// Unicode CLDR: the number, the name of the unit in the plural form of the number, and the words of the tense. It formats a number of units, or
/// the time between two dates in the largest unit that fits in it. The instances are immutable and thread-safe.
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
    private const long TicksPerWeek = TimeSpan.TicksPerDay * 7;

    // The average Gregorian year: 365.2425 days
    private const long TicksPerYear = TimeSpan.TicksPerDay * 3652425 / 10000;
    private const long TicksPerMonth = TicksPerYear / 12;

    private static readonly BoundedCache<(string Locale, string NumberingSystem, RelativeTimeStyle Style, RelativeTimeNumeric Numeric), RelativeTimeFormatter> Cache = new(CldrPackageData.CacheCapacity);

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

        var numberLocale = PackageNumberFormat.GetLocale(locale);
        var key = (numberLocale.Name, numberLocale.NumberingSystem, style, numeric);
        return Cache.TryGetValue(key, out var formatter) ? formatter : Cache.GetOrAdd(key, new RelativeTimeFormatter(PackageNumberFormat.CreateRecord(numberLocale), style, numeric));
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

        var builder = new StringBuilder();
        foreach (var part in RelativeTimeFormatting.PartitionRelativeTimePattern(_record, value, GetUnitName(unit)))
        {
            builder.Append(part.Value);
        }

        return builder.ToString();
    }

    /// <summary>
    /// Gets the pattern of a unit in a tense and a plural form, to give it to code that formats the relative times itself: "in {0} days".
    /// <c>{0}</c> is the place of the number, written without its sign. The pattern has none when the form has no number, such as the one of 1 and 2 in Arabic.
    /// </summary>
    /// <param name="unit">The unit.</param>
    /// <param name="tense">The tense: the past for the negative numbers, the future for zero and the positive numbers.</param>
    /// <param name="category">The plural form of the number, from <see cref="PluralRules.Get(string, PluralRuleType)"/> with <see cref="Locale"/>. A form that the language does not have is <see cref="PluralCategory.Other"/>.</param>
    /// <returns>The pattern.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="unit"/>, <paramref name="tense"/> or <paramref name="category"/> is not valid.</exception>
    /// <example>
    /// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Globalization.RelativeTime.Tests/RelativeTimeFormatterTests.cs" ref:region="RelativeTimeFormatter_Patterns" ref:dedent="true">
    /// var formatter = RelativeTimeFormatter.Get("en");
    /// Assert.Equal("in {0} day", formatter.GetPattern(RelativeTimeUnit.Day, RelativeTimeTense.Future, PluralCategory.One));
    /// Assert.Equal("{0} days ago", formatter.GetPattern(RelativeTimeUnit.Day, RelativeTimeTense.Past, PluralCategory.Other));
    ///
    /// // The words that RelativeTimeNumeric.Auto uses instead of a number
    /// Assert.Equal("yesterday", formatter.GetPhrase(-1, RelativeTimeUnit.Day));
    /// Assert.Null(formatter.GetPhrase(-5, RelativeTimeUnit.Day));
    /// </code>
    /// </example>
    public string GetPattern(RelativeTimeUnit unit, RelativeTimeTense tense, PluralCategory category)
    {
        var field = RelativeTimeFormatting.GetField(GetUnitName(unit), _record.Style);
        if (tense is not (RelativeTimeTense.Past or RelativeTimeTense.Future))
            throw new ArgumentOutOfRangeException(nameof(tense), tense, "The tense is not valid.");

        if (category is < PluralCategory.Other or > PluralCategory.Many)
            throw new ArgumentOutOfRangeException(nameof(category), category, "The plural category is not valid.");

        return RelativeTimeFormatting.GetPattern(_record.DataLocale, field, tense is RelativeTimeTense.Past ? "past" : "future", PluralSelection.GetName(category));
    }

    /// <summary>
    /// Gets the words that replace a number of units with <see cref="RelativeTimeNumeric.Auto"/>: "yesterday" for -1 day, "now" for 0 second. They do not depend
    /// on <see cref="Numeric"/>.
    /// </summary>
    /// <param name="value">The number of units: negative in the past, positive in the future.</param>
    /// <param name="unit">The unit.</param>
    /// <returns>The words, or <see langword="null"/> when the locale has none for this number.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="unit"/> is not valid.</exception>
    public string? GetPhrase(int value, RelativeTimeUnit unit) => RelativeTimeFormatting.GetWords(_record.DataLocale, RelativeTimeFormatting.GetField(GetUnitName(unit), _record.Style), value);

    /// <summary>Formats the time between now and a date, in the largest unit that fits in it: "in 3 days", "2 hours ago", "yesterday".</summary>
    /// <param name="dateTime">The date: in the past ("3 days ago") or in the future ("in 3 days").</param>
    /// <param name="timeProvider">The provider of the current time. When <see langword="null"/>, <see cref="TimeProvider.System"/> is used.</param>
    /// <returns>The text of the relative time.</returns>
    /// <remarks>The unit is chosen as by <see cref="Format(TimeSpan)"/>.</remarks>
    /// <example>
    /// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Globalization.RelativeTime.Tests/RelativeTimeFormatterTests.cs" ref:region="RelativeTimeFormatter_Dates" ref:dedent="true">
    /// var timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 12, 19, 12, 0, 0, TimeSpan.Zero));
    /// var formatter = RelativeTimeFormatter.Get("en", numeric: RelativeTimeNumeric.Auto);
    /// Assert.Equal("now", formatter.Format(timeProvider.GetUtcNow(), timeProvider));
    /// Assert.Equal("5 minutes ago", formatter.Format(new DateTimeOffset(2026, 12, 19, 11, 55, 0, TimeSpan.Zero), timeProvider));
    /// Assert.Equal("yesterday", formatter.Format(new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.Zero), timeProvider));
    /// Assert.Equal("in 3 weeks", formatter.Format(new DateTimeOffset(2027, 1, 10, 0, 0, 0, TimeSpan.Zero), timeProvider));
    ///
    /// // The time between two dates, or a time from now
    /// Assert.Equal("next year", formatter.Format(new DateTimeOffset(2028, 3, 1, 0, 0, 0, TimeSpan.Zero), relativeTo: new DateTimeOffset(2026, 12, 19, 0, 0, 0, TimeSpan.Zero)));
    /// Assert.Equal("il y a 2 heures", RelativeTimeFormatter.Get("fr", numeric: RelativeTimeNumeric.Auto).Format(TimeSpan.FromHours(-2)));
    /// </code>
    /// </example>
    public string Format(DateTimeOffset dateTime, TimeProvider? timeProvider = null) => Format(dateTime, (timeProvider ?? TimeProvider.System).GetUtcNow());

    /// <summary>Formats the time between now and a date, in the largest unit that fits in it: "in 3 days", "2 hours ago", "yesterday".</summary>
    /// <param name="dateTime">
    /// The date: in the past ("3 days ago") or in the future ("in 3 days"). Its kind must be <see cref="DateTimeKind.Utc"/> or
    /// <see cref="DateTimeKind.Local"/>: a local date is read in the <see cref="TimeProvider.LocalTimeZone"/> of the time provider.
    /// </param>
    /// <param name="timeProvider">The provider of the current time. When <see langword="null"/>, <see cref="TimeProvider.System"/> is used.</param>
    /// <returns>The text of the relative time.</returns>
    /// <exception cref="ArgumentException">
    /// The kind of <paramref name="dateTime"/> is <see cref="DateTimeKind.Unspecified"/>, or it is a local date that does not exist in the time
    /// zone of the time provider, such as a time skipped when the clocks go forward, and the zone is not the local time zone of the system.
    /// </exception>
    /// <remarks>The unit is chosen as by <see cref="Format(TimeSpan)"/>.</remarks>
    public string Format(DateTime dateTime, TimeProvider? timeProvider = null)
    {
        timeProvider ??= TimeProvider.System;
        var utcDateTime = dateTime.Kind switch
        {
            DateTimeKind.Utc => dateTime,

            // ToUniversalTime knows which occurrence of a repeated time a local date is, but only for the local time zone of the system
            DateTimeKind.Local when timeProvider.LocalTimeZone.Equals(TimeZoneInfo.Local) => dateTime.ToUniversalTime(),
            DateTimeKind.Local => TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(dateTime, DateTimeKind.Unspecified), timeProvider.LocalTimeZone),
            _ => throw new ArgumentException("The kind of the date must be Utc or Local.", nameof(dateTime)),
        };

        return Format(utcDateTime - timeProvider.GetUtcNow().UtcDateTime);
    }

    /// <summary>Formats the time between two dates, in the largest unit that fits in it, as seen from <paramref name="relativeTo"/>: "in 3 days", "2 hours ago".</summary>
    /// <param name="dateTime">The date to describe: in the past ("3 days ago") when it is before <paramref name="relativeTo"/>, else in the future ("in 3 days").</param>
    /// <param name="relativeTo">The date the relative time is seen from, such as the current time.</param>
    /// <returns>The text of the relative time.</returns>
    /// <remarks>The unit is chosen as by <see cref="Format(TimeSpan)"/>.</remarks>
    public string Format(DateTimeOffset dateTime, DateTimeOffset relativeTo) => Format(dateTime - relativeTo);

    /// <summary>Formats a time before or after now, in the largest unit that fits in it: "in 3 days", "2 hours ago", "yesterday".</summary>
    /// <param name="offset">The time from now: negative in the past ("3 days ago"), positive or zero in the future ("in 3 days").</param>
    /// <returns>The text of the relative time.</returns>
    /// <remarks>
    /// <para>
    /// The unit is the largest that fits in the time: seconds under a minute, then minutes, hours, days under a week, weeks under a month, months
    /// under a year, and years. A month is a twelfth of the average Gregorian year of 365.2425 days, so the result does not depend on the calendar.
    /// The number is the count of whole units: 1 hour and 59 minutes is "1 hour", and less than a second is 0 seconds.
    /// </para>
    /// <para>
    /// With <see cref="RelativeTimeNumeric.Auto"/>, the words of the locale replace the numbers they have words for: "now", "yesterday", "next week".
    /// The units are counted in elapsed time, not in calendar days: 23 hours before 9 AM is "23 hours ago", not "yesterday".
    /// </para>
    /// </remarks>
    public string Format(TimeSpan offset)
    {
        var ticks = offset.Ticks;
        var magnitude = ticks < 0 ? (ulong)-(ticks + 1) + 1 : (ulong)ticks;
        var (unit, ticksPerUnit) = magnitude switch
        {
            < TimeSpan.TicksPerMinute => (RelativeTimeUnit.Second, TimeSpan.TicksPerSecond),
            < TimeSpan.TicksPerHour => (RelativeTimeUnit.Minute, TimeSpan.TicksPerMinute),
            < TimeSpan.TicksPerDay => (RelativeTimeUnit.Hour, TimeSpan.TicksPerHour),
            < TicksPerWeek => (RelativeTimeUnit.Day, TimeSpan.TicksPerDay),
            < TicksPerMonth => (RelativeTimeUnit.Week, TicksPerWeek),
            < TicksPerYear => (RelativeTimeUnit.Month, TicksPerMonth),
            _ => (RelativeTimeUnit.Year, TicksPerYear),
        };

        // A time in the past is negative, even when it is less than a unit: -0 is "0 seconds ago"
        var count = (double)(magnitude / (ulong)ticksPerUnit);
        return Format(ticks < 0 ? -count : count, unit);
    }

    private static string GetUnitName(RelativeTimeUnit unit) => (uint)unit < (uint)UnitNames.Length ? UnitNames[(int)unit] : throw new ArgumentOutOfRangeException(nameof(unit), unit, "The unit is not valid.");
}
