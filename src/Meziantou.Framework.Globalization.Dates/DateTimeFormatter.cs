using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using Meziantou.Framework.Globalization.Cldr;

namespace Meziantou.Framework.Globalization;

/// <summary>
/// Formats dates and times in a locale from the fields to display, as <c>Intl.DateTimeFormat</c> does, with the data of
/// the Unicode CLDR and the IANA time zone database: the locale chooses the order of the fields, their separators and the
/// words around them ("Jan 3, 2026", "3 janv. 2026", "2026年1月3日"). The dates are in the Gregorian calendar. The instances
/// are immutable and thread-safe.
/// </summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Globalization.Dates.Tests/DateTimeFormatterTests.cs" ref:region="DateTimeFormatter_Usage" ref:dedent="true">
/// var date = new DateTimeOffset(2026, 1, 3, 13, 5, 0, TimeSpan.Zero);
///
/// var formatter = DateTimeFormatter.Get("en-US", new DateTimeFormatOptions { DateStyle = DateTimeStyle.Medium });
/// Assert.Equal("Jan 3, 2026", formatter.Format(date));
///
/// var french = DateTimeFormatter.Get("fr", new DateTimeFormatOptions { DateStyle = DateTimeStyle.Medium });
/// Assert.Equal("3 janv. 2026", french.Format(date));
/// </code>
/// </example>
public sealed class DateTimeFormatter
{
    // The key is the resolved locale and the options with the canonical time zone, so that the spellings of a locale or a
    // time zone ("en-US", "EN_us", "en-US-x-abc", "europe/paris") share one formatter
    private static readonly BoundedCache<(string Locale, DateTimeFormatOptions Options), DateTimeFormatter> Cache = new(CldrPackageData.CacheCapacity);

    // The key is the arguments of Get: the formatters already used are found without resolving the locale and the options
    private static readonly BoundedCache<(string Locale, DateTimeFormatOptions Options), DateTimeFormatter> ArgumentsCache = new(CldrPackageData.CacheCapacity);
    private static readonly DateTimeFormatOptions DefaultOptions = new();
    private static readonly CldrTimeZone PlainTimeZone = CldrTimeZone.FromOffset(0);
    private static readonly HourCycle[] HourCycles = [HourCycle.H11, HourCycle.H12, HourCycle.H23, HourCycle.H24];

    private readonly DateTimeFormats _formats;
    private readonly DateTimeLocaleData _data;
    private readonly string _numberingSystem;
    private readonly string _hourCycle;
    private readonly CldrTimeZone? _timeZone;
    private readonly DateTimeFormatContext _plainContext;
    private readonly DateTimeFormatContext? _zonedContext;

    private DateTimeFormatter(Resolution resolution, DateTimeFormatOptions options)
    {
        Locale = resolution.Locale;
        _numberingSystem = resolution.NumberingSystem;
        _hourCycle = resolution.HourCycle;
        _timeZone = resolution.TimeZone;
        _data = DateTimeLocaleData.Get(resolution.DataLocale, "gregory");

        var components = new DateTimeComponents { HourCycle = _hourCycle };
        foreach (var (property, value) in GetComponents(options))
        {
            components.Set(property, value);
        }

        _formats = DateTimeFormatSelection.Select(_data, components, ToString(options.DateStyle), ToString(options.TimeStyle), _hourCycle, DateTimeRequired.Any, DateTimeDefaults.Date, zoned: false);
        _plainContext = CreateCachedContext(PlainTimeZone);
        _zonedContext = _timeZone is null ? null : CreateCachedContext(_timeZone);
        Options = options;
    }

    /// <summary>Gets the version of the Unicode CLDR the data comes from.</summary>
    public static string CldrVersion => CldrPackageData.CldrVersion;

    /// <summary>
    /// Gets the locale whose data is used: the available locale of the CLDR that matches the requested one (<c>en-US</c>,
    /// <c>fr</c>), with the keywords of the extension that the formatter supports (<c>ca-gregory</c>, <c>hc</c>, <c>nu</c>), as
    /// <c>resolvedOptions().locale</c>.
    /// </summary>
    public string Locale { get; }

    /// <summary>Gets the options of the formatter. The time zone is in its canonical form (<c>Europe/Paris</c>, <c>+05:30</c>).</summary>
    public DateTimeFormatOptions Options { get; }

    /// <summary>Gets the pattern of the CLDR that formats the instants (<c>MMM d, y</c>): the letters are the fields, as in UTS 35.</summary>
    public string Pattern => _formats.Format.Pattern;

    /// <summary>Gets the formatter of a locale.</summary>
    /// <param name="locale">
    /// A BCP 47 language tag, such as <c>fr</c>, <c>en-AU</c> or <c>ar-EG-u-nu-latn</c>. The case is ignored, and <c>_</c> is accepted as a separator.
    /// The data comes from the locale or its nearest parent in the CLDR. The <c>nu</c> (numbering system) and <c>hc</c> (hour cycle) keywords are supported; the
    /// <c>ca</c> keyword is ignored, except <c>gregory</c>: the dates are in the Gregorian calendar.
    /// </param>
    /// <param name="options">The fields to display and the time zone, or <see langword="null"/> to display the year, the month and the day.</param>
    /// <returns>The formatter.</returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="locale"/> is not a well-formed language tag, an option is out of range, a style is combined with a
    /// field, or the time zone is unknown.
    /// </exception>
    public static DateTimeFormatter Get(string locale, DateTimeFormatOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(locale);
        options ??= DefaultOptions;
        var arguments = (locale, options);
        if (ArgumentsCache.TryGetValue(arguments, out var formatter))
            return formatter;

        ValidateOptions(options);

        var resolution = Resolve(locale, options);
        if (resolution.TimeZone is not null)
        {
            options = options with { TimeZone = resolution.TimeZone.Identifier };
        }

        var key = (resolution.Locale, options);
        if (!Cache.TryGetValue(key, out formatter))
        {
            formatter = Cache.GetOrAdd(key, new DateTimeFormatter(resolution, options));
        }

        // The other parts of a language tag, such as the private use subtags, have no limit
        return locale.Length > CldrPackageData.MaximumCachedTagLength ? formatter : ArgumentsCache.GetOrAdd(arguments, formatter);
    }

    /// <summary>Gets the formatter of a culture.</summary>
    /// <param name="culture">The culture. The invariant culture has no language: the formatter uses the data of the root.</param>
    /// <param name="options">The fields to display and the time zone, or <see langword="null"/> to display the year, the month and the day.</param>
    /// <returns>The formatter.</returns>
    /// <exception cref="ArgumentException">The name of the culture is not a well-formed language tag, or the options are not valid.</exception>
    public static DateTimeFormatter Get(CultureInfo culture, DateTimeFormatOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(culture);

        return Get(culture.Name.Length == 0 ? "und" : culture.Name, options);
    }

    /// <summary>Gets the formatter of a locale.</summary>
    /// <param name="locale">The locale.</param>
    /// <param name="options">The fields to display and the time zone, or <see langword="null"/> to display the year, the month and the day.</param>
    /// <returns>The formatter.</returns>
    /// <exception cref="ArgumentException">The options are not valid.</exception>
    public static DateTimeFormatter Get(Locale locale, DateTimeFormatOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(locale);

        return Get(locale.Name, options);
    }

    /// <summary>Formats an instant, in the time zone of the options, else in the offset of the value.</summary>
    /// <param name="value">The instant.</param>
    /// <returns>The text.</returns>
    public string Format(DateTimeOffset value)
    {
        var parts = new List<DateTimePart>();
        Cldr.DateTimeFormatter.FormatPattern(GetContext(value), _formats.Format, ToEpochNanoseconds(value), isPlain: false, parts);
        return Concat(parts);
    }

    /// <summary>Formats a date and time, as <see cref="DateTimeOffset"/> does: a <see cref="DateTimeKind.Utc"/> value is an instant at offset 0, another one is a local time.</summary>
    /// <param name="value">The date and time.</param>
    /// <returns>The text.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="value"/> is a local time whose UTC time is out of the range of <see cref="DateTime"/> (<see cref="DateTime.MinValue"/>
    /// in a time zone ahead of UTC), as for <see cref="DateTimeOffset(DateTime)"/>.
    /// </exception>
    public string Format(DateTime value) => Format(new DateTimeOffset(value));

    /// <summary>Formats a date, without time zone: the fields of the time and the time zone are not displayed.</summary>
    /// <param name="value">The date.</param>
    /// <returns>The text.</returns>
    /// <exception cref="InvalidOperationException">The options display no field of a date (a <see cref="DateTimeFormatOptions.TimeStyle"/>, or only fields of the time).</exception>
    public string Format(DateOnly value)
    {
        var format = _formats.PlainDate ?? throw new InvalidOperationException("The options of the formatter display no field of a date");
        var parts = new List<DateTimePart>();
        Cldr.DateTimeFormatter.FormatPattern(_plainContext, format, ToEpochNanoseconds(value), isPlain: true, parts);
        return Concat(parts);
    }

    /// <summary>Formats a time of day, without time zone: the fields of the date and the time zone are not displayed.</summary>
    /// <param name="value">The time.</param>
    /// <returns>The text.</returns>
    /// <exception cref="InvalidOperationException">The options display no field of a time (a <see cref="DateTimeFormatOptions.DateStyle"/>, or only fields of the date).</exception>
    public string Format(TimeOnly value)
    {
        var format = _formats.PlainTime ?? throw new InvalidOperationException("The options of the formatter display no field of a time");
        var parts = new List<DateTimePart>();
        Cldr.DateTimeFormatter.FormatPattern(_plainContext, format, (Int128)value.Ticks * 100, isPlain: true, parts);
        return Concat(parts);
    }

    /// <summary>
    /// Formats a range of instants, in the time zone of the options, else in the offset of <paramref name="start"/>. The
    /// fields that the two instants share are displayed once ("Jan 3 – 5, 2026"); the same text as <see cref="Format(DateTimeOffset)"/> when they are equal.
    /// </summary>
    /// <param name="start">The first instant.</param>
    /// <param name="end">The last instant.</param>
    /// <returns>The text.</returns>
    public string FormatRange(DateTimeOffset start, DateTimeOffset end)
    {
        var parts = DateIntervalFormatter.Format(GetContext(start), _formats.Format, ToEpochNanoseconds(start), ToEpochNanoseconds(end), isPlain: false);
        return Concat(parts);
    }

    /// <summary>Formats a range of dates and times, as <see cref="DateTimeOffset"/> converts them.</summary>
    /// <param name="start">The first date and time.</param>
    /// <param name="end">The last date and time.</param>
    /// <returns>The text.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A value is a local time whose UTC time is out of the range of <see cref="DateTime"/>, as for <see cref="DateTimeOffset(DateTime)"/>.</exception>
    public string FormatRange(DateTime start, DateTime end) => FormatRange(new DateTimeOffset(start), new DateTimeOffset(end));

    /// <summary>Formats a range of dates, without time zone ("Jan 3 – 5, 2026").</summary>
    /// <param name="start">The first date.</param>
    /// <param name="end">The last date.</param>
    /// <returns>The text.</returns>
    /// <exception cref="InvalidOperationException">The options display no field of a date.</exception>
    public string FormatRange(DateOnly start, DateOnly end)
    {
        var format = _formats.PlainDate ?? throw new InvalidOperationException("The options of the formatter display no field of a date");
        var parts = DateIntervalFormatter.Format(_plainContext, format, ToEpochNanoseconds(start), ToEpochNanoseconds(end), isPlain: true);
        return Concat(parts);
    }

    private DateTimeFormatContext CreateContext(CldrTimeZone timeZone) => new()
    {
        Locale = Locale,
        Data = _data,
        Calendar = "gregory",
        NumberingSystem = _numberingSystem,
        TimeZoneIdentifier = timeZone.Identifier,
        TimeZone = timeZone,
        HourCycle = _hourCycle,
    };

    // The context of the time zone of the options, else of the offset of the value
    private DateTimeFormatContext GetContext(DateTimeOffset value) => _zonedContext ?? CreateContext(CldrTimeZone.FromOffset((int)value.Offset.TotalMinutes));

    // A context shared by the calls: its lazy values are computed now, so that the threads only read it
    private DateTimeFormatContext CreateCachedContext(CldrTimeZone timeZone)
    {
        var context = CreateContext(timeZone);
        _ = context.Digits;
        _ = context.DecimalSeparator;
        return context;
    }

    private static Int128 ToEpochNanoseconds(DateTimeOffset value) => (Int128)(value.UtcTicks - DateTime.UnixEpoch.Ticks) * 100;

    private static Int128 ToEpochNanoseconds(DateOnly value) => (Int128)(value.DayNumber - DateOnly.FromDateTime(DateTime.UnixEpoch).DayNumber) * 86_400_000_000_000;

    private static string Concat(List<DateTimePart> parts)
    {
        var result = new StringBuilder();
        foreach (var part in parts)
        {
            result.Append(part.Value);
        }

        return result.ToString();
    }

    // ResolveLocale: the available locale, and the keywords of the extension that the formatter supports, as
    // resolvedOptions().locale; and the hour cycle, the numbering system and the time zone
    private static Resolution Resolve(string locale, DateTimeFormatOptions options)
    {
        var tag = LanguageTag.Parse(locale.Replace('_', '-')) ?? throw new ArgumentException($"'{locale}' is not a well-formed BCP 47 language tag", nameof(locale));
        tag.Canonicalize();

        CldrTimeZone? timeZone = null;
        if (options.TimeZone is not null && !TryParseTimeZone(options.TimeZone, out timeZone))
            throw new ArgumentException($"'{options.TimeZone}' is not a time zone of the IANA time zone database or an offset such as '+05:30'", nameof(options));

        if ((options.DateStyle is not null || options.TimeStyle is not null) && GetComponents(options).Any(component => component.Value is not null))
            throw new ArgumentException("The date and time styles cannot be combined with the fields to display", nameof(options));

        var data = CldrSource.Locales.FindLocale(LocaleInfo.GetLanguageId(tag), out var dataLocale);
        var supportedKeywords = new List<KeyValuePair<string, string>>();
        if (tag.GetKeyword("ca") is "gregory")
        {
            supportedKeywords.Add(new("ca", "gregory"));
        }

        var numberingSystem = LocaleInfo.GetDefaultNumberingSystem(LanguageTag.Parse(dataLocale)!);
        if (tag.GetKeyword("nu") is { } nu && LocaleInfo.IsAvailableNumberingSystem(nu))
        {
            numberingSystem = nu;
            supportedKeywords.Add(new("nu", nu));
        }

        // The option replaces the keyword; the keyword stays in the locale when the option has the same value
        var keywordHourCycle = tag.GetKeyword("hc") is "h11" or "h12" or "h23" or "h24" ? tag.GetKeyword("hc") : null;
        var hourCycle = options.HourCycle is { } optionHourCycle ? ToString(optionHourCycle) : keywordHourCycle ?? DateTimeFormatLocaleData.GetHourCycles(dataLocale).Default;
        if (keywordHourCycle is not null && keywordHourCycle == hourCycle)
        {
            supportedKeywords.Add(new("hc", keywordHourCycle));
        }

        var resolvedTag = LanguageTag.Parse(dataLocale)!;
        foreach (var keyword in supportedKeywords.OrderBy(keyword => keyword.Key, StringComparer.Ordinal))
        {
            resolvedTag.SetKeyword(keyword.Key, keyword.Value);
        }

        return new Resolution(resolvedTag.ToString(), data, numberingSystem, hourCycle, timeZone);
    }

    private static bool TryParseTimeZone(string timeZone, [NotNullWhen(true)] out CldrTimeZone? result)
    {
        if (timeZone.Length > 0 && timeZone[0] is '+' or '-')
        {
            if (TryParseOffset(timeZone, out var offsetMinutes))
            {
                result = CldrTimeZone.FromOffset(offsetMinutes);
                return true;
            }
        }
        else if (TimeZoneDatabase.Default.TryGetTimeZone(timeZone, out var record))
        {
            result = CldrTimeZone.FromNamed(record);
            return true;
        }

        result = null;
        return false;
    }

    // ±HH, ±HHMM or ±HH:MM
    private static bool TryParseOffset(string value, out int offsetMinutes)
    {
        offsetMinutes = 0;
        var sign = value[0] is '+' ? 1 : -1;
        var digits = value.AsSpan(1);
        if (digits.Length == 5 && digits[2] == ':')
        {
            digits = string.Concat(digits[..2], digits[3..]);
        }

        // int.TryParse accepts trailing NUL characters
        if (digits.Length is not (2 or 4) || digits.ContainsAnyExceptInRange('0', '9') || !int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var value2))
            return false;

        var hours = digits.Length == 2 ? value2 : value2 / 100;
        var minutes = digits.Length == 2 ? 0 : value2 % 100;
        if (hours > 23 || minutes > 59)
            return false;

        offsetMinutes = sign * ((hours * 60) + minutes);
        return true;
    }

    private static void ValidateOptions(DateTimeFormatOptions options)
    {
        if (options.FractionalSecondDigits is < 1 or > 3)
            throw new ArgumentOutOfRangeException(nameof(options), options.FractionalSecondDigits, "The number of digits of the fraction of the second must be 1, 2 or 3");

        if ((options.HourCycle is { } hourCycle && Array.IndexOf(HourCycles, hourCycle) < 0)
            || (options.DateStyle is { } dateStyle && !Enum.IsDefined(dateStyle))
            || (options.TimeStyle is { } timeStyle && !Enum.IsDefined(timeStyle))
            || (options.Weekday is { } weekday && !Enum.IsDefined(weekday))
            || (options.Era is { } era && !Enum.IsDefined(era))
            || (options.Year is { } year && !Enum.IsDefined(year))
            || (options.Month is { } month && !Enum.IsDefined(month))
            || (options.Day is { } day && !Enum.IsDefined(day))
            || (options.DayPeriod is { } dayPeriod && !Enum.IsDefined(dayPeriod))
            || (options.Hour is { } hour && !Enum.IsDefined(hour))
            || (options.Minute is { } minute && !Enum.IsDefined(minute))
            || (options.Second is { } second && !Enum.IsDefined(second))
            || (options.TimeZoneName is { } timeZoneName && !Enum.IsDefined(timeZoneName)))
        {
            throw new ArgumentOutOfRangeException(nameof(options), "An option has a value that is not defined by its enumeration");
        }
    }

    // The options of Intl.DateTimeFormat, in the order of the table "Components of date and time formats"
    private static IEnumerable<(string Property, object? Value)> GetComponents(DateTimeFormatOptions options)
    {
        yield return ("weekday", ToString(options.Weekday));
        yield return ("era", ToString(options.Era));
        yield return ("year", ToString(options.Year));
        yield return ("month", options.Month switch
        {
            null => null,
            MonthDisplay.Numeric => "numeric",
            MonthDisplay.TwoDigit => "2-digit",
            MonthDisplay.Narrow => "narrow",
            MonthDisplay.Short => "short",
            _ => "long",
        });
        yield return ("day", ToString(options.Day));
        yield return ("dayPeriod", ToString(options.DayPeriod));
        yield return ("hour", ToString(options.Hour));
        yield return ("minute", ToString(options.Minute));
        yield return ("second", ToString(options.Second));
        yield return ("fractionalSecondDigits", options.FractionalSecondDigits);
        yield return ("timeZoneName", options.TimeZoneName switch
        {
            null => null,
            TimeZoneNameDisplay.Short => "short",
            TimeZoneNameDisplay.Long => "long",
            TimeZoneNameDisplay.ShortOffset => "shortOffset",
            TimeZoneNameDisplay.LongOffset => "longOffset",
            TimeZoneNameDisplay.ShortGeneric => "shortGeneric",
            _ => "longGeneric",
        });
    }

    private static string? ToString(DateTimeStyle? value) => value switch
    {
        null => null,
        DateTimeStyle.Full => "full",
        DateTimeStyle.Long => "long",
        DateTimeStyle.Medium => "medium",
        _ => "short",
    };

    private static string? ToString(DateTimeTextWidth? value) => value switch
    {
        null => null,
        DateTimeTextWidth.Narrow => "narrow",
        DateTimeTextWidth.Short => "short",
        _ => "long",
    };

    private static string? ToString(DateTimeNumericDisplay? value) => value switch
    {
        null => null,
        DateTimeNumericDisplay.Numeric => "numeric",
        _ => "2-digit",
    };

    private static string ToString(HourCycle value) => value switch
    {
        HourCycle.H11 => "h11",
        HourCycle.H12 => "h12",
        HourCycle.H24 => "h24",
        _ => "h23",
    };

    private sealed record Resolution(string Locale, CldrLocale DataLocale, string NumberingSystem, string HourCycle, CldrTimeZone? TimeZone);
}
