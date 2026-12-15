using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Globalization.Cldr;

/// <summary>
/// The ToLocalTime record of ECMA-402: the fields of an instant in a time zone and a calendar. The month is the index of
/// the CLDR month names of the calendar (for the Hebrew calendar, 6 is Adar I and 7 is Adar or Adar II).
/// </summary>
[StructLayout(LayoutKind.Auto)]
internal struct DateTimeLocalTime
{
    /// <summary>Gets or sets the UTC instant, in seconds since the epoch (to find the metazone).</summary>
    public long EpochSeconds { get; set; }

    /// <summary>Gets or sets the offset of the time zone, in seconds.</summary>
    public int OffsetSeconds { get; set; }

    public bool InDst { get; set; }

    /// <summary>Gets or sets the day of the week, 1 (Monday) to 7 (Sunday).</summary>
    public int Weekday { get; set; }

    /// <summary>Gets or sets the index of the era in the CLDR data of the calendar, or -1 when the calendar has no era.</summary>
    public int Era { get; set; }

    /// <summary>Gets or sets whether <see cref="Era"/> is an era of the Gregorian calendar (the eras a calendar inherits: calendarData inheritEras).</summary>
    public bool IsGregorianEra { get; set; }

    /// <summary>Gets or sets the year of the era (or the year of the calendar when it has no era).</summary>
    public long Year { get; set; }

    /// <summary>Gets or sets the arithmetic year of the calendar.</summary>
    public long ExtendedYear { get; set; }

    /// <summary>Gets or sets the related ISO year (chinese and dangi), or null.</summary>
    public long? RelatedYear { get; set; }

    /// <summary>Gets or sets the year of the sexagenary cycle, 1 to 60 (chinese and dangi), or null.</summary>
    public int? CyclicYear { get; set; }

    public int Month { get; set; }

    /// <summary>Gets or sets the number of the month displayed by the numeric formats (the ordinal month for the Hebrew calendar).</summary>
    public int NumericMonth { get; set; }

    /// <summary>Gets or sets whether the month is a leap month (chinese and dangi).</summary>
    public bool IsLeapMonth { get; set; }

    /// <summary>Gets or sets whether the year is a leap year (the name of Adar II in the Hebrew calendar).</summary>
    public bool IsLeapYear { get; set; }

    public int Day { get; set; }

    public int Hour { get; set; }

    public int Minute { get; set; }

    public int Second { get; set; }

    public int Millisecond { get; set; }

    /// <summary>The value compared by formatRange for the date fields (era, year, month, day).</summary>
    public readonly (int Era, long Year, int Month, bool Leap, int Day) DateKey => (Era, ExtendedYear, Month, IsLeapMonth, Day);
}

/// <summary>Computes the ToLocalTime records.</summary>
internal static partial class DateTimeLocalTimeCalculator
{
    private const long NanosecondsPerMillisecond = 1_000_000;
    private const long MillisecondsPerDay = 86_400_000;

    /// <summary>ToLocalTime(epochNs, calendar, timeZone)</summary>
    public static DateTimeLocalTime ToLocalTime(Int128 epochNanoseconds, string calendar, CldrTimeZone timeZone)
    {
        var epochMilliseconds = (long)FloorDivide(epochNanoseconds, NanosecondsPerMillisecond);
        var epochSeconds = CalendarMath.FloorDivide(epochMilliseconds, 1000);
        int offsetSeconds;
        var inDst = false;
        if (timeZone.Zone is { } zone)
        {
            var type = zone.GetLocalTimeType(epochSeconds);
            offsetSeconds = type.OffsetSeconds;
            inDst = type.IsDaylightSavingTime;

            // A negative daylight saving time (e.g. Europe/Dublin, whose winter time is the "daylight" time of the
            // database) is the standard time, as in the rearguard format of the database that ICU uses
            var other = zone.GetLocalTimeType(epochSeconds + (182L * 86_400));
            if (other.IsDaylightSavingTime == type.IsDaylightSavingTime)
            {
                other = zone.GetLocalTimeType(epochSeconds - (182L * 86_400));
            }

            if (other.IsDaylightSavingTime != type.IsDaylightSavingTime)
            {
                if (type.IsDaylightSavingTime && type.OffsetSeconds < other.OffsetSeconds)
                {
                    inDst = false;
                }
                else if (!type.IsDaylightSavingTime && type.OffsetSeconds > other.OffsetSeconds)
                {
                    inDst = true;
                }
            }
        }
        else
        {
            offsetSeconds = timeZone.OffsetMinutes * 60;
        }

        var localMilliseconds = epochMilliseconds + (offsetSeconds * 1000L);
        var days = CalendarMath.FloorDivide(localMilliseconds, MillisecondsPerDay);
        var timeOfDay = (int)(localMilliseconds - (days * MillisecondsPerDay));
        var result = new DateTimeLocalTime
        {
            EpochSeconds = epochSeconds,
            OffsetSeconds = offsetSeconds,
            InDst = inDst,
            Hour = timeOfDay / 3_600_000,
            Minute = timeOfDay / 60_000 % 60,
            Second = timeOfDay / 1000 % 60,
            Millisecond = timeOfDay % 1000,
            Weekday = (int)CalendarMath.FloorModulo(days + 3, 7) + 1,
        };

        CalendarMath.CivilFromDays(days, out var isoYear, out var isoMonth, out var isoDay);
        SetDate(ref result, calendar, isoYear, isoMonth, isoDay, days);
        return result;
    }

    private static Int128 FloorDivide(Int128 value, Int128 divisor)
    {
        var quotient = value / divisor;
        if (value % divisor != 0 && (value < 0) != (divisor < 0))
        {
            quotient--;
        }

        return quotient;
    }

    private static void SetDate(ref DateTimeLocalTime result, string calendar, long isoYear, int isoMonth, int isoDay, long epochDays)
    {
        if (calendar is "gregory" or "iso8601" || !TrySetCalendarDate(ref result, calendar, isoYear, isoMonth, isoDay, epochDays))
        {
            result.Era = isoYear <= 0 ? 0 : 1;
            result.Year = isoYear <= 0 ? 1 - isoYear : isoYear;
            result.ExtendedYear = isoYear;
            result.Month = isoMonth;
            result.NumericMonth = isoMonth;
            result.Day = isoDay;
        }
    }

    /// <summary>
    /// Sets the date fields in a calendar other than the Gregorian calendar (the assembly that compiles the shared code
    /// implements it); false when the calendar is not supported: the date is in the Gregorian calendar.
    /// </summary>
    private static partial bool TrySetCalendarDate(ref DateTimeLocalTime result, string calendar, long isoYear, int isoMonth, int isoDay, long epochDays);
}
