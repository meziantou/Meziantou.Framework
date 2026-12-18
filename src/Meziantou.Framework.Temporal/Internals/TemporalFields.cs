using Meziantou.Framework.Temporal.Core;
using static Meziantou.Framework.Temporal.Core.TemporalOperations;

namespace Meziantou.Framework.Temporal;

/// <summary>Builds the Calendar Fields Records of the methods that take fields (From, With, ToPlainDate), as PrepareCalendarFields does for a property bag.</summary>
internal static class TemporalFields
{
    public static CalendarFields Create(string calendar, CalendarFieldNames fieldNames, int? year, int? month, string? monthCode, int? day, string? era, int? eraYear, bool partial)
    {
        fieldNames |= TemporalCalendars.Get(calendar).ExtraFields(fieldNames & CalendarFieldNames.YearMonthDay);
        var result = new CalendarFields();
        var any = false;
        if (era is not null || eraYear is not null)
        {
            if ((fieldNames & CalendarFieldNames.Era) == CalendarFieldNames.None)
                throw new ArgumentException("The calendar '" + calendar + "' has no eras", era is not null ? nameof(era) : nameof(eraYear));

            result.Era = era;
            result.EraYear = eraYear;
            any = true;
        }

        if (year is { } yearValue)
        {
            CheckAllowed(fieldNames, CalendarFieldNames.Year, nameof(year));
            result.Year = yearValue;
            any = true;
        }

        if (month is { } monthValue)
        {
            CheckAllowed(fieldNames, CalendarFieldNames.Month, nameof(month));
            if (monthValue < 1)
                throw new ArgumentOutOfRangeException(nameof(month), monthValue, "The month must be positive");

            result.Month = monthValue;
            any = true;
        }

        if (monthCode is not null)
        {
            CheckAllowed(fieldNames, CalendarFieldNames.MonthCode, nameof(monthCode));
            if (!TemporalParser.TryParseMonthCode(monthCode, out var monthNumber, out var isLeapMonth))
                throw new ArgumentOutOfRangeException(nameof(monthCode), monthCode, "The month code '" + monthCode + "' is not valid");

            result.MonthCode = CreateMonthCode(monthNumber, isLeapMonth);
            any = true;
        }

        if (day is { } dayValue)
        {
            CheckAllowed(fieldNames, CalendarFieldNames.Day, nameof(day));
            if (dayValue < 1)
                throw new ArgumentOutOfRangeException(nameof(day), dayValue, "The day must be positive");

            result.Day = dayValue;
            any = true;
        }

        if (partial && !any && (fieldNames & CalendarFieldNames.Time) == CalendarFieldNames.None)
            throw new ArgumentException("At least one field must be specified", paramName: null);

        return result;
    }

    public static void SetTime(CalendarFields fields, int? hour, int? minute, int? second, int? millisecond, int? microsecond, int? nanosecond)
    {
        if (hour is { } h)
        {
            fields.Hour = h;
        }

        if (minute is { } m)
        {
            fields.Minute = m;
        }

        if (second is { } s)
        {
            fields.Second = s;
        }

        if (millisecond is { } ms)
        {
            fields.Millisecond = ms;
        }

        if (microsecond is { } us)
        {
            fields.Microsecond = us;
        }

        if (nanosecond is { } ns)
        {
            fields.Nanosecond = ns;
        }
    }

    public static bool HasAny(int? a, int? b, int? c, int? d, int? e, int? f) => a.HasValue || b.HasValue || c.HasValue || d.HasValue || e.HasValue || f.HasValue;

    private static void CheckAllowed(CalendarFieldNames fieldNames, CalendarFieldNames name, string paramName)
    {
        if ((fieldNames & name) == CalendarFieldNames.None)
            throw new ArgumentException("The field is not supported by this type", paramName);
    }
}
