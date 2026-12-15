namespace Meziantou.Framework.Globalization.Cldr;

// The package supports only the Gregorian calendar
internal static partial class DateTimeLocalTimeCalculator
{
    private static partial bool TrySetCalendarDate(ref DateTimeLocalTime result, string calendar, long isoYear, int isoMonth, int isoDay, long epochDays) => false;
}
