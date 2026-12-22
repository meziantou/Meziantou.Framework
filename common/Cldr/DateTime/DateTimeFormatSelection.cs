using System.Collections.Concurrent;
using System.Text;

namespace Meziantou.Framework.Globalization.Cldr;

/// <summary>The fields that CreateDateTimeFormat requires (the required argument of CreateDateTimeFormat and GetDateTimeFormat).</summary>
internal enum DateTimeRequired
{
    Date,
    Time,
    YearMonth,
    MonthDay,
    Any,
}

/// <summary>The fields that CreateDateTimeFormat adds when none is requested (the defaults argument).</summary>
internal enum DateTimeDefaults
{
    Date,
    Time,
    YearMonth,
    MonthDay,
    ZonedDateTime,
    All,
}

/// <summary>The formats of a date-time format: the one of the values it was created for, and the ones of each kind of value (Temporal).</summary>
internal sealed class DateTimeFormats
{
    /// <summary>[[DateTimeFormat]]</summary>
    public required DateTimeFormatRecord Format { get; init; }

    /// <summary>[[TemporalPlainDateFormat]], or null when the options have no date field.</summary>
    public DateTimeFormatRecord? PlainDate { get; init; }

    /// <summary>[[TemporalPlainYearMonthFormat]]</summary>
    public DateTimeFormatRecord? PlainYearMonth { get; init; }

    /// <summary>[[TemporalPlainMonthDayFormat]]</summary>
    public DateTimeFormatRecord? PlainMonthDay { get; init; }

    /// <summary>[[TemporalPlainTimeFormat]], or null when the options have no time field.</summary>
    public DateTimeFormatRecord? PlainTime { get; init; }

    /// <summary>[[TemporalPlainDateTimeFormat]]</summary>
    public required DateTimeFormatRecord PlainDateTime { get; init; }

    /// <summary>[[TemporalInstantFormat]]</summary>
    public required DateTimeFormatRecord Instant { get; init; }
}

/// <summary>The selection of the patterns of CreateDateTimeFormat: the formats of the styles or of the components of the options.</summary>
internal static class DateTimeFormatSelection
{
    private static readonly string[] DateFields = ["weekday", "era", "year", "month", "day"];
    private static readonly string[] YearMonthFields = ["era", "year", "month"];
    private static readonly string[] MonthDayFields = ["month", "day"];
    private static readonly string[] TimeFields = ["dayPeriod", "hour", "minute", "second", "fractionalSecondDigits"];
    private static readonly string[] DateTimeFields = ["weekday", "era", "year", "month", "day", "dayPeriod", "hour", "minute", "second", "fractionalSecondDigits"];
    private static readonly string[] AnyPresentFields = ["weekday", "year", "month", "day", "dayPeriod", "hour", "minute", "second", "fractionalSecondDigits"];

    // The rows of the table "Components of date and time formats": the property and its values
    public static readonly (string Property, string[] Values)[] Components =
    [
        ("weekday", ["narrow", "short", "long"]),
        ("era", ["narrow", "short", "long"]),
        ("year", ["2-digit", "numeric"]),
        ("month", ["2-digit", "numeric", "narrow", "short", "long"]),
        ("day", ["2-digit", "numeric"]),
        ("dayPeriod", ["narrow", "short", "long"]),
        ("hour", ["2-digit", "numeric"]),
        ("minute", ["2-digit", "numeric"]),
        ("second", ["2-digit", "numeric"]),
        ("fractionalSecondDigits", []),
        ("timeZoneName", ["short", "long", "shortOffset", "longOffset", "shortGeneric", "longGeneric"]),
    ];

    private static readonly ConcurrentDictionary<(DateTimeLocaleData Data, string Key), DateTimeFormatRecord> Formats = new();

    // The options of a script have hundreds of thousands of combinations: the cache is cleared when it is full
    private const int MaxCachedFormats = 2048;

    // ConcurrentDictionary.Count takes all the locks of the dictionary: the number of entries is tracked separately
    private static int s_formatCount;

    /// <summary>Gets the number of cached formats (for the tests).</summary>
    internal static int CachedFormatCount => Formats.Count;

    private static DateTimeFormatRecord GetOrAddFormat<TState>(DateTimeLocaleData data, string key, TState state, Func<(DateTimeLocaleData Data, string Key), TState, DateTimeFormatRecord> create)
    {
        if (Formats.TryGetValue((data, key), out var format))
            return format;

        format = create((data, key), state);
        if (Interlocked.Increment(ref s_formatCount) > MaxCachedFormats)
        {
            Interlocked.Exchange(ref s_formatCount, 1);
            Formats.Clear();
        }

        return Formats.GetOrAdd((data, key), format);
    }

    /// <summary>
    /// The formats of CreateDateTimeFormat (steps after the resolution of the options): the formats of the styles when
    /// <paramref name="dateStyle"/> or <paramref name="timeStyle"/> is set, else of the components of the options.
    /// </summary>
    /// <remarks><paramref name="zoned"/>: whether the format is the one of Temporal.ZonedDateTime.prototype.toLocaleString (the time zone name is a default field).</remarks>
    public static DateTimeFormats Select(DateTimeLocaleData data, DateTimeComponents formatOptions, string? dateStyle, string? timeStyle, string hc, DateTimeRequired required, DateTimeDefaults defaults, bool zoned)
    {
        if (dateStyle is not null || timeStyle is not null)
        {
            var bestFormat = DateTimeStyleFormat(data, dateStyle, timeStyle, hc);
            return new DateTimeFormats
            {
                Format = bestFormat,
                PlainDate = dateStyle is null ? null : AdjustDateTimeStyleFormat(data, bestFormat, DateFields, hc),
                PlainYearMonth = dateStyle is null ? null : AdjustDateTimeStyleFormat(data, bestFormat, YearMonthFields, hc),
                PlainMonthDay = dateStyle is null ? null : AdjustDateTimeStyleFormat(data, bestFormat, MonthDayFields, hc),
                PlainTime = timeStyle is null ? null : AdjustDateTimeStyleFormat(data, bestFormat, TimeFields, hc),
                PlainDateTime = AdjustDateTimeStyleFormat(data, bestFormat, DateTimeFields, hc),
                Instant = bestFormat,
            };
        }

        return new DateTimeFormats
        {
            Format = GetDateTimeFormat(data, formatOptions, required, defaults, inheritAll: true)!,
            PlainDate = GetDateTimeFormat(data, formatOptions, DateTimeRequired.Date, DateTimeDefaults.Date, inheritAll: false),
            PlainYearMonth = GetDateTimeFormat(data, formatOptions, DateTimeRequired.YearMonth, DateTimeDefaults.YearMonth, inheritAll: false),
            PlainMonthDay = GetDateTimeFormat(data, formatOptions, DateTimeRequired.MonthDay, DateTimeDefaults.MonthDay, inheritAll: false),
            PlainTime = GetDateTimeFormat(data, formatOptions, DateTimeRequired.Time, DateTimeDefaults.Time, inheritAll: false),
            PlainDateTime = GetDateTimeFormat(data, formatOptions, DateTimeRequired.Any, DateTimeDefaults.All, inheritAll: false)!,
            Instant = zoned
                ? GetDateTimeFormat(data, formatOptions, DateTimeRequired.Any, DateTimeDefaults.ZonedDateTime, inheritAll: true)!
                : GetDateTimeFormat(data, formatOptions, DateTimeRequired.Any, DateTimeDefaults.All, inheritAll: true)!,
        };
    }

    /// <summary>GetDateTimeFormat(formats, matcher, options, required, defaults, inherit): the best format, or null.</summary>
    private static DateTimeFormatRecord? GetDateTimeFormat(DateTimeLocaleData data, DateTimeComponents options, DateTimeRequired required, DateTimeDefaults defaults, bool inheritAll)
    {
        ReadOnlySpan<string> requiredOptions = required switch
        {
            DateTimeRequired.Date => ["weekday", "year", "month", "day"],
            DateTimeRequired.Time => ["dayPeriod", "hour", "minute", "second", "fractionalSecondDigits"],
            DateTimeRequired.YearMonth => ["year", "month"],
            DateTimeRequired.MonthDay => ["month", "day"],
            _ => ["weekday", "year", "month", "day", "dayPeriod", "hour", "minute", "second", "fractionalSecondDigits"],
        };

        ReadOnlySpan<string> defaultOptions = defaults switch
        {
            DateTimeDefaults.Date => ["year", "month", "day"],
            DateTimeDefaults.Time => ["hour", "minute", "second"],
            DateTimeDefaults.YearMonth => ["year", "month"],
            DateTimeDefaults.MonthDay => ["month", "day"],
            _ => ["year", "month", "day", "hour", "minute", "second"],
        };

        DateTimeComponents formatOptions;
        if (inheritAll)
        {
            formatOptions = options.Clone();
        }
        else
        {
            formatOptions = new DateTimeComponents();
            if (required is DateTimeRequired.Date or DateTimeRequired.YearMonth or DateTimeRequired.Any)
            {
                formatOptions.Era = options.Era;
            }

            if (required is DateTimeRequired.Time or DateTimeRequired.Any)
            {
                formatOptions.HourCycle = options.HourCycle;
            }
        }

        var anyPresent = false;
        foreach (var property in AnyPresentFields)
        {
            if (options.Get(property) is not null)
            {
                anyPresent = true;
            }
        }

        var needDefaults = true;
        foreach (var property in requiredOptions)
        {
            var value = options.Get(property);
            if (value is not null)
            {
                formatOptions.Set(property, value);
                needDefaults = false;
            }
        }

        if (needDefaults)
        {
            if (anyPresent && !inheritAll)
                return null;

            foreach (var property in defaultOptions)
            {
                formatOptions.Set(property, "numeric");
            }

            if (defaults is DateTimeDefaults.ZonedDateTime && formatOptions.TimeZoneName is null)
            {
                formatOptions.TimeZoneName = "short";
            }
        }

        return GetBestFormat(data, formatOptions, options.HourCycle);
    }

    /// <summary>AdjustDateTimeStyleFormat(formats, baseFormat, matcher, allowedOptions)</summary>
    private static DateTimeFormatRecord AdjustDateTimeStyleFormat(DateTimeLocaleData data, DateTimeFormatRecord baseFormat, string[] allowedOptions, string hourCycle)
    {
        var anyConflictingFields = false;
        foreach (var (property, _) in Components)
        {
            if (baseFormat.Components.Get(property) is not null && Array.IndexOf(allowedOptions, property) < 0)
            {
                anyConflictingFields = true;
            }
        }

        if (!anyConflictingFields)
            return baseFormat;

        var formatOptions = new DateTimeComponents();
        foreach (var property in allowedOptions)
        {
            if (baseFormat.Components.Get(property) is { } value)
            {
                formatOptions.Set(property, value);
            }
        }

        return GetBestFormat(data, formatOptions, hourCycle);
    }

    // BestFitFormatMatcher (also used for "basic": the patterns of the locale are generated, not enumerated)
    private static DateTimeFormatRecord GetBestFormat(DateTimeLocaleData data, DateTimeComponents options, string? hourCycle)
    {
        var skeleton = options.ToSkeleton(hourCycle);
        return GetOrAddFormat(data, skeleton + "|" + hourCycle, hourCycle, static (key, hourCycle) =>
        {
            var pattern = key.Data.Generator.GetBestPattern(key.Key[..key.Key.IndexOf('|', StringComparison.Ordinal)]);
            if (DateTimePattern.GetHourCycleOfPattern(pattern) is not null)
            {
                pattern = DateTimePattern.ReplaceHourCycle(pattern, hourCycle);
            }

            return new DateTimeFormatRecord(key.Data, pattern);
        });
    }

    /// <summary>DateTimeStyleFormat(dateStyle, timeStyle, styles): the pattern of the styles, with the hour cycle of the format.</summary>
    private static DateTimeFormatRecord DateTimeStyleFormat(DateTimeLocaleData data, string? dateStyle, string? timeStyle, string hourCycle)
    {
        return GetOrAddFormat(data, "style|" + dateStyle + "|" + timeStyle + "|" + hourCycle, (dateStyle, timeStyle, hourCycle), static (key, state) =>
        {
            var (dateStyle, timeStyle, hourCycle) = state;
            var data = key.Data;
            string pattern;
            if (dateStyle is not null && timeStyle is not null)
            {
                pattern = DateTimePatternGenerator.CombineDateTime(data.GetDateTimeFormat(dateStyle), data.GetDateFormat(dateStyle), data.GetTimeFormat(timeStyle));
            }
            else if (timeStyle is not null)
            {
                pattern = data.GetTimeFormat(timeStyle);
            }
            else
            {
                pattern = data.GetDateFormat(dateStyle!);
            }

            if (timeStyle is not null && DateTimePattern.GetHourCycleOfPattern(data.GetTimeFormat(timeStyle)) != hourCycle)
            {
                // The pattern of another hour cycle: the pattern of its skeleton with the hour of the hour cycle (as V8)
                var skeleton = ReplaceHourInSkeleton(DateTimeSkeleton.Create(pattern).GetSkeleton(), hourCycle);
                pattern = DateTimePattern.ReplaceHourCycle(data.Generator.GetBestPattern(skeleton), hourCycle);
            }

            var numberOverrides = dateStyle is null ? null : ParseNumberOverrides(data.GetString("dateFormats/" + dateStyle + "-numbers"));
            return new DateTimeFormatRecord(data, pattern) { DateStyle = dateStyle, TimeStyle = timeStyle, NumberOverrides = numberOverrides };
        });
    }

    // The "numbers" attribute of a date pattern: "hebr" (every date field) or "d=hanidays;y=..." (the fields of the letters)
    private static Dictionary<char, string>? ParseNumberOverrides(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return null;

        var result = new Dictionary<char, string>();
        foreach (var item in value.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = item.IndexOf('=', StringComparison.Ordinal);
            if (separator < 0)
            {
                foreach (var symbol in "GyYuUrQqMLwWdDFEecg")
                {
                    result[symbol] = item;
                }
            }
            else
            {
                foreach (var symbol in item.AsSpan(0, separator))
                {
                    result[symbol] = item[(separator + 1)..];
                }
            }
        }

        return result;
    }

    // The skeleton with the hour letter of an hour cycle, without the day periods (V8's ReplaceSkeleton)
    private static string ReplaceHourInSkeleton(string skeleton, string hourCycle)
    {
        var hourSymbol = DateTimePattern.GetHourSymbol(hourCycle);
        var result = new StringBuilder(skeleton.Length);
        foreach (var c in skeleton)
        {
            switch (c)
            {
                case 'a' or 'b' or 'B':
                    break;
                case 'h' or 'H' or 'K' or 'k':
                    result.Append(hourSymbol);
                    break;
                default:
                    result.Append(c);
                    break;
            }
        }

        return result.ToString();
    }
}
