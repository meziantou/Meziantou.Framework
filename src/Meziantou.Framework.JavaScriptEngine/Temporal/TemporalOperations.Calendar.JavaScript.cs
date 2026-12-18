namespace Meziantou.Framework.Temporal.Core;

internal static partial class TemporalOperations
{
    /// <summary>ToTemporalCalendarIdentifier(temporalCalendarLike)</summary>
    public static string ToTemporalCalendarIdentifier(JsValue temporalCalendarLike)
    {
        switch (temporalCalendarLike.Cell)
        {
            case JsPlainDate date:
                return date.Calendar;
            case JsPlainDateTime dateTime:
                return dateTime.Calendar;
            case JsPlainMonthDay monthDay:
                return monthDay.Calendar;
            case JsPlainYearMonth yearMonth:
                return yearMonth.Calendar;
            case JsZonedDateTime zonedDateTime:
                return zonedDateTime.Calendar;
            case JsString str:
                return CanonicalizeCalendar(ParseTemporalCalendarString(str.ToString()));
            default:
                return ThrowHelper.ThrowTypeError<string>("The calendar must be a string or a Temporal object");
        }
    }

    /// <summary>GetTemporalCalendarIdentifierWithISODefault(item)</summary>
    public static string GetTemporalCalendarIdentifierWithIsoDefault(JsObject item)
    {
        switch (item)
        {
            case JsPlainDate date:
                return date.Calendar;
            case JsPlainDateTime dateTime:
                return dateTime.Calendar;
            case JsPlainMonthDay monthDay:
                return monthDay.Calendar;
            case JsPlainYearMonth yearMonth:
                return yearMonth.Calendar;
            case JsZonedDateTime zonedDateTime:
                return zonedDateTime.Calendar;
        }

        var calendarLike = item.Get("calendar");
        if (calendarLike.IsUndefined)
            return IsoCalendar;

        return ToTemporalCalendarIdentifier(calendarLike);
    }

    /// <summary>ParseMonthCode(argument)</summary>
    public static (int MonthNumber, bool IsLeapMonth) ParseMonthCode(JsValue argument)
    {
        var monthCode = JsOperations.ToPrimitive(argument, JsOperations.PreferredType.String);
        if (monthCode.Cell is not JsString str)
            return ThrowHelper.ThrowTypeError<(int, bool)>("The monthCode must be a string");

        var text = str.ToString();
        if (!TemporalParser.TryParseMonthCode(text, out var monthNumber, out var isLeapMonth))
            return ThrowHelper.ThrowRangeError<(int, bool)>("The month code '" + text + "' is not valid");

        return (monthNumber, isLeapMonth);
    }

    /// <summary>
    /// PrepareCalendarFields(calendar, fields, calendarFieldNames, nonCalendarFieldNames, requiredFieldNames): when
    /// <paramref name="partial"/> is true, requiredFieldNames is partial.
    /// </summary>
    public static CalendarFields PrepareCalendarFields(string calendar, JsObject fields, CalendarFieldNames fieldNames, CalendarFieldNames requiredFieldNames, bool partial)
    {
        fieldNames |= TemporalCalendars.Get(calendar).ExtraFields(fieldNames & CalendarFieldNames.YearMonthDay);
        var result = new CalendarFields();
        var any = false;

        // The property names in lexicographic code unit order
        if ((fieldNames & CalendarFieldNames.Day) != 0)
        {
            var value = fields.Get("day");
            if (!value.IsUndefined)
            {
                any = true;
                result.Day = ToPositiveIntegerWithTruncation(value);
            }
            else
            {
                CheckRequired(CalendarFieldNames.Day, "day");
            }
        }

        if ((fieldNames & CalendarFieldNames.Era) != 0)
        {
            var value = fields.Get("era");
            if (!value.IsUndefined)
            {
                any = true;
                result.Era = JsOperations.ToString(value);
            }
            else
            {
                CheckRequired(CalendarFieldNames.Era, "era");
            }
        }

        if ((fieldNames & CalendarFieldNames.EraYear) != 0)
        {
            var value = fields.Get("eraYear");
            if (!value.IsUndefined)
            {
                any = true;
                result.EraYear = ToIntegerWithTruncation(value);
            }
            else
            {
                CheckRequired(CalendarFieldNames.EraYear, "eraYear");
            }
        }

        if ((fieldNames & CalendarFieldNames.Hour) != 0)
        {
            result.Hour = ReadTimeField("hour", CalendarFieldNames.Hour);
        }

        if ((fieldNames & CalendarFieldNames.Microsecond) != 0)
        {
            result.Microsecond = ReadTimeField("microsecond", CalendarFieldNames.Microsecond);
        }

        if ((fieldNames & CalendarFieldNames.Millisecond) != 0)
        {
            result.Millisecond = ReadTimeField("millisecond", CalendarFieldNames.Millisecond);
        }

        if ((fieldNames & CalendarFieldNames.Minute) != 0)
        {
            result.Minute = ReadTimeField("minute", CalendarFieldNames.Minute);
        }

        if ((fieldNames & CalendarFieldNames.Month) != 0)
        {
            var value = fields.Get("month");
            if (!value.IsUndefined)
            {
                any = true;
                result.Month = ToPositiveIntegerWithTruncation(value);
            }
            else
            {
                CheckRequired(CalendarFieldNames.Month, "month");
            }
        }

        if ((fieldNames & CalendarFieldNames.MonthCode) != 0)
        {
            var value = fields.Get("monthCode");
            if (!value.IsUndefined)
            {
                any = true;
                var (monthNumber, isLeapMonth) = ParseMonthCode(value);
                result.MonthCode = CreateMonthCode(monthNumber, isLeapMonth);
            }
            else
            {
                CheckRequired(CalendarFieldNames.MonthCode, "monthCode");
            }
        }

        if ((fieldNames & CalendarFieldNames.Nanosecond) != 0)
        {
            result.Nanosecond = ReadTimeField("nanosecond", CalendarFieldNames.Nanosecond);
        }

        if ((fieldNames & CalendarFieldNames.Offset) != 0)
        {
            var value = fields.Get("offset");
            if (!value.IsUndefined)
            {
                any = true;
                result.OffsetString = ToOffsetString(value);
            }
            else
            {
                CheckRequired(CalendarFieldNames.Offset, "offset");
            }
        }

        if ((fieldNames & CalendarFieldNames.Second) != 0)
        {
            result.Second = ReadTimeField("second", CalendarFieldNames.Second);
        }

        if ((fieldNames & CalendarFieldNames.TimeZone) != 0)
        {
            var value = fields.Get("timeZone");
            if (!value.IsUndefined)
            {
                any = true;
                result.TimeZone = ToTemporalTimeZoneIdentifier(value);
            }
            else
            {
                CheckRequired(CalendarFieldNames.TimeZone, "timeZone");
            }
        }

        if ((fieldNames & CalendarFieldNames.Year) != 0)
        {
            var value = fields.Get("year");
            if (!value.IsUndefined)
            {
                any = true;
                result.Year = ToIntegerWithTruncation(value);
            }
            else
            {
                CheckRequired(CalendarFieldNames.Year, "year");
            }
        }

        if (partial && !any)
            return ThrowHelper.ThrowTypeError<CalendarFields>("The object must have at least one recognized property");

        return result;

        double? ReadTimeField(string property, CalendarFieldNames key)
        {
            var value = fields.Get(property);
            if (!value.IsUndefined)
            {
                any = true;
                return ToIntegerWithTruncation(value);
            }

            if (partial)
                return null;

            CheckRequired(key, property);
            return 0;
        }

        void CheckRequired(CalendarFieldNames key, string property)
        {
            if (!partial && (requiredFieldNames & key) != 0)
                ThrowHelper.ThrowTypeError("The property '" + property + "' is required");
        }
    }
}
