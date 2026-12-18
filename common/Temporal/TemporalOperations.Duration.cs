using System.Numerics;

namespace Meziantou.Framework.Temporal.Core;

internal static partial class TemporalOperations
{
    private const double TwoPow32 = 4_294_967_296;

    private const double MaxTimeDurationSeconds = 9_007_199_254_740_992;

    // ------------------------------------------------------------------------------------------------------------------
    // Validity and creation
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>IsValidDuration(years, months, weeks, days, hours, minutes, seconds, milliseconds, microseconds, nanoseconds)</summary>
    public static bool IsValidDuration(double years, double months, double weeks, double days, double hours, double minutes, double seconds, double milliseconds, double microseconds, double nanoseconds)
    {
        var sign = 0;
        if (!CheckSign(years, ref sign) || !CheckSign(months, ref sign) || !CheckSign(weeks, ref sign) || !CheckSign(days, ref sign) || !CheckSign(hours, ref sign)
            || !CheckSign(minutes, ref sign) || !CheckSign(seconds, ref sign) || !CheckSign(milliseconds, ref sign) || !CheckSign(microseconds, ref sign) || !CheckSign(nanoseconds, ref sign))
        {
            return false;
        }

        if (Math.Abs(years) >= TwoPow32 || Math.Abs(months) >= TwoPow32 || Math.Abs(weeks) >= TwoPow32)
            return false;

        // Each term has the same sign: a term larger than the limit makes the duration invalid (and avoids an overflow)
        if (Math.Abs(days) * 86_400 >= MaxTimeDurationSeconds * 2
            || Math.Abs(hours) * 3_600 >= MaxTimeDurationSeconds * 2
            || Math.Abs(minutes) * 60 >= MaxTimeDurationSeconds * 2
            || Math.Abs(seconds) >= MaxTimeDurationSeconds * 2
            || Math.Abs(milliseconds) / 1e3 >= MaxTimeDurationSeconds * 2
            || Math.Abs(microseconds) / 1e6 >= MaxTimeDurationSeconds * 2
            || Math.Abs(nanoseconds) / 1e9 >= MaxTimeDurationSeconds * 2)
        {
            return false;
        }

        var normalizedNanoseconds = TemporalMath.ToInt128(days) * TemporalMath.NsPerDay
            + TemporalMath.ToInt128(hours) * 3_600_000_000_000
            + TemporalMath.ToInt128(minutes) * 60_000_000_000
            + TemporalMath.ToInt128(seconds) * 1_000_000_000
            + TemporalMath.ToInt128(milliseconds) * 1_000_000
            + TemporalMath.ToInt128(microseconds) * 1_000
            + TemporalMath.ToInt128(nanoseconds);
        return Int128.Abs(normalizedNanoseconds) <= TemporalMath.MaxTimeDuration;

        static bool CheckSign(double value, ref int sign)
        {
            if (value < 0)
            {
                if (sign > 0)
                    return false;

                sign = -1;
            }
            else if (value > 0)
            {
                if (sign < 0)
                    return false;

                sign = 1;
            }

            return true;
        }
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Internal Duration Records
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>TimeDurationFromComponents(hours, minutes, seconds, milliseconds, microseconds, nanoseconds)</summary>
    public static Int128 TimeDurationFromComponents(double hours, double minutes, double seconds, double milliseconds, double microseconds, double nanoseconds)
    {
        return (TemporalMath.ToInt128(hours) * 3_600_000_000_000)
            + (TemporalMath.ToInt128(minutes) * 60_000_000_000)
            + (TemporalMath.ToInt128(seconds) * 1_000_000_000)
            + (TemporalMath.ToInt128(milliseconds) * 1_000_000)
            + (TemporalMath.ToInt128(microseconds) * 1000)
            + TemporalMath.ToInt128(nanoseconds);
    }

    /// <summary>CreateDateDurationRecord(years, months, weeks, days)</summary>
    public static DateDuration CreateDateDurationRecord(long years, long months, long weeks, long days)
    {
        if (!IsValidDuration(years, months, weeks, days, 0, 0, 0, 0, 0, 0))
            return ThrowHelper.ThrowRangeError<DateDuration>("The duration is not valid");

        return new DateDuration(years, months, weeks, days);
    }

    /// <summary>AdjustDateDurationRecord(dateDuration, days, weeks, months)</summary>
    public static DateDuration AdjustDateDurationRecord(DateDuration dateDuration, long days, long? weeks = null, long? months = null)
    {
        return CreateDateDurationRecord(dateDuration.Years, months ?? dateDuration.Months, weeks ?? dateDuration.Weeks, days);
    }

    /// <summary>AddTimeDuration(one, two)</summary>
    public static Int128 AddTimeDuration(Int128 one, Int128 two)
    {
        var result = one + two;
        if (Int128.Abs(result) > TemporalMath.MaxTimeDuration)
            return ThrowHelper.ThrowRangeError<Int128>("The duration is too large");

        return result;
    }

    /// <summary>Add24HourDaysToTimeDuration(d, days)</summary>
    public static Int128 Add24HourDaysToTimeDuration(Int128 d, long days)
    {
        var result = d + ((Int128)days * TemporalMath.NsPerDay);
        if (Int128.Abs(result) > TemporalMath.MaxTimeDuration)
            return ThrowHelper.ThrowRangeError<Int128>("The duration is too large");

        return result;
    }

    /// <summary>RoundTimeDurationToIncrement(d, increment, roundingMode)</summary>
    public static Int128 RoundTimeDurationToIncrement(Int128 d, Int128 increment, TemporalRoundingMode roundingMode)
    {
        var rounded = TemporalMath.RoundNumberToIncrement(d, increment, roundingMode);
        if (Int128.Abs(rounded) > TemporalMath.MaxTimeDuration)
            return ThrowHelper.ThrowRangeError<Int128>("The duration is too large");

        return rounded;
    }

    /// <summary>RoundTimeDuration(timeDuration, increment, unit, roundingMode)</summary>
    public static Int128 RoundTimeDuration(Int128 timeDuration, long increment, TemporalUnit unit, TemporalRoundingMode roundingMode)
    {
        return RoundTimeDurationToIncrement(timeDuration, (Int128)TemporalMath.UnitLengthNs(unit) * increment, roundingMode);
    }

    /// <summary>TotalTimeDuration(timeDuration, unit)</summary>
    public static double TotalTimeDuration(Int128 timeDuration, TemporalUnit unit) => TemporalMath.RationalToDouble((BigInteger)timeDuration, TemporalMath.UnitLengthNs(unit));

    // ------------------------------------------------------------------------------------------------------------------
    // Rounding relative to a date-time
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>DateDurationDays(dateDuration, plainRelativeTo): the date and the calendar of plainRelativeTo</summary>
    public static long DateDurationDays(DateDuration dateDuration, IsoDate relativeToDate, string calendar)
    {
        var yearsMonthsWeeksDuration = AdjustDateDurationRecord(dateDuration, 0);
        if (yearsMonthsWeeksDuration.Sign == 0)
            return dateDuration.Days;

        var later = CalendarDateAdd(calendar, relativeToDate, yearsMonthsWeeksDuration, TemporalOverflow.Constrain);
        var epochDays1 = IsoDateToEpochDays(relativeToDate);
        var epochDays2 = IsoDateToEpochDays(later);
        return dateDuration.Days + (epochDays2 - epochDays1);
    }

    private static Int128 EpochNanosecondsForDateTime(IsoDateTime dateTime, TemporalTimeZone? timeZone)
    {
        if (timeZone is null)
            return GetUtcEpochNanoseconds(dateTime);

        return GetEpochNanosecondsFor(timeZone, dateTime, TemporalDisambiguation.Compatible);
    }

    /// <summary>ComputeNudgeWindow(sign, duration, originEpochNs, isoDateTime, timeZone, calendar, increment, unit, additionalShift)</summary>
    private static (long R1, long R2, Int128 StartEpochNs, Int128 EndEpochNs, InternalDuration StartDuration, InternalDuration EndDuration) ComputeNudgeWindow(int sign, InternalDuration duration, Int128 originEpochNs, IsoDateTime isoDateTime, TemporalTimeZone? timeZone, string calendar, long increment, TemporalUnit unit, bool additionalShift)
    {
        long r1, r2;
        DateDuration startDateDuration, endDateDuration;
        switch (unit)
        {
            case TemporalUnit.Year:
                {
                    var years = TemporalMath.RoundNumberToIncrement(duration.Date.Years, increment, TemporalRoundingMode.Trunc);
                    r1 = additionalShift ? years + (increment * sign) : years;
                    r2 = r1 + (increment * sign);
                    startDateDuration = CreateDateDurationRecord(r1, 0, 0, 0);
                    endDateDuration = CreateDateDurationRecord(r2, 0, 0, 0);
                    break;
                }

            case TemporalUnit.Month:
                {
                    var months = TemporalMath.RoundNumberToIncrement(duration.Date.Months, increment, TemporalRoundingMode.Trunc);
                    r1 = additionalShift ? months + (increment * sign) : months;
                    r2 = r1 + (increment * sign);
                    startDateDuration = AdjustDateDurationRecord(duration.Date, 0, 0, r1);
                    endDateDuration = AdjustDateDurationRecord(duration.Date, 0, 0, r2);
                    break;
                }

            case TemporalUnit.Week:
                {
                    var yearsMonths = AdjustDateDurationRecord(duration.Date, 0, 0);
                    var weeksStart = CalendarDateAdd(calendar, isoDateTime.Date, yearsMonths, TemporalOverflow.Constrain);
                    var weeksEnd = AddDaysToIsoDate(weeksStart, duration.Date.Days);
                    var untilResult = CalendarDateUntil(calendar, weeksStart, weeksEnd, TemporalUnit.Week);
                    var weeks = TemporalMath.RoundNumberToIncrement(duration.Date.Weeks + untilResult.Weeks, increment, TemporalRoundingMode.Trunc);
                    r1 = weeks;
                    r2 = weeks + (increment * sign);
                    startDateDuration = AdjustDateDurationRecord(duration.Date, 0, r1);
                    endDateDuration = AdjustDateDurationRecord(duration.Date, 0, r2);
                    break;
                }

            default:
                {
                    var days = TemporalMath.RoundNumberToIncrement(duration.Date.Days, increment, TemporalRoundingMode.Trunc);
                    r1 = days;
                    r2 = days + (increment * sign);
                    startDateDuration = AdjustDateDurationRecord(duration.Date, r1);
                    endDateDuration = AdjustDateDurationRecord(duration.Date, r2);
                    break;
                }
        }

        // The specification tests r1 = 0, but the start is the origin only when the whole start duration is zero (the
        // larger units of a week or day window are part of it): test262's exact-multiple-of-larger-unit tests
        Int128 startEpochNs;
        if (startDateDuration.Sign == 0)
        {
            startEpochNs = originEpochNs;
        }
        else
        {
            var start = CalendarDateAdd(calendar, isoDateTime.Date, startDateDuration, TemporalOverflow.Constrain);
            startEpochNs = EpochNanosecondsForDateTime(new IsoDateTime(start, isoDateTime.Time), timeZone);
        }

        var end = CalendarDateAdd(calendar, isoDateTime.Date, endDateDuration, TemporalOverflow.Constrain);
        var endEpochNs = EpochNanosecondsForDateTime(new IsoDateTime(end, isoDateTime.Time), timeZone);
        return (r1, r2, startEpochNs, endEpochNs, new InternalDuration(startDateDuration, 0), new InternalDuration(endDateDuration, 0));
    }

    /// <summary>NudgeToCalendarUnit(sign, duration, originEpochNs, destEpochNs, isoDateTime, timeZone, calendar, increment, unit, roundingMode): the total is returned as a fraction.</summary>
    private static (DurationNudgeResult NudgeResult, BigInteger TotalNumerator, BigInteger TotalDenominator) NudgeToCalendarUnit(int sign, InternalDuration duration, Int128 originEpochNs, Int128 destEpochNs, IsoDateTime isoDateTime, TemporalTimeZone? timeZone, string calendar, long increment, TemporalUnit unit, TemporalRoundingMode roundingMode)
    {
        var didExpandCalendarUnit = false;
        var nudgeWindow = ComputeNudgeWindow(sign, duration, originEpochNs, isoDateTime, timeZone, calendar, increment, unit, additionalShift: false);
        var startEpochNs = nudgeWindow.StartEpochNs;
        var endEpochNs = nudgeWindow.EndEpochNs;
        var inWindow = sign == 1 ? startEpochNs <= destEpochNs && destEpochNs <= endEpochNs : endEpochNs <= destEpochNs && destEpochNs <= startEpochNs;
        if (!inWindow)
        {
            nudgeWindow = ComputeNudgeWindow(sign, duration, originEpochNs, isoDateTime, timeZone, calendar, increment, unit, additionalShift: true);
            didExpandCalendarUnit = true;
        }

        var r1 = nudgeWindow.R1;
        var r2 = nudgeWindow.R2;
        startEpochNs = nudgeWindow.StartEpochNs;
        endEpochNs = nudgeWindow.EndEpochNs;
        if (startEpochNs == endEpochNs)
            return ThrowHelper.ThrowRangeError<(DurationNudgeResult, BigInteger, BigInteger)>("The duration cannot be rounded");

        // progress = (destEpochNs - startEpochNs) / (endEpochNs - startEpochNs); total = r1 + progress \u00D7 increment \u00D7 sign
        var progressNumerator = (BigInteger)(destEpochNs - startEpochNs);
        var progressDenominator = (BigInteger)(endEpochNs - startEpochNs);
        var totalNumerator = (r1 * progressDenominator) + (progressNumerator * increment * sign);
        var totalDenominator = progressDenominator;

        var absoluteNumerator = BigInteger.Abs(progressNumerator);
        var absoluteDenominator = BigInteger.Abs(progressDenominator);
        bool roundsToR2;
        if (absoluteNumerator == absoluteDenominator)
        {
            roundsToR2 = true;
        }
        else if (absoluteNumerator.IsZero)
        {
            roundsToR2 = false;
        }
        else
        {
            var unsignedRoundingMode = TemporalMath.GetUnsignedRoundingMode(roundingMode, sign < 0);
            var r1IsEven = (Math.Abs(r1) / increment) % 2 == 0;
            roundsToR2 = TemporalMath.RoundsUp(absoluteNumerator, absoluteDenominator, r1IsEven, unsignedRoundingMode);
        }

        DurationNudgeResult nudgeResult;
        if (roundsToR2)
        {
            didExpandCalendarUnit = true;
            nudgeResult = new DurationNudgeResult(nudgeWindow.EndDuration, endEpochNs, didExpandCalendarUnit);
        }
        else
        {
            nudgeResult = new DurationNudgeResult(nudgeWindow.StartDuration, startEpochNs, didExpandCalendarUnit);
        }

        _ = r2;
        return (nudgeResult, totalNumerator, totalDenominator);
    }

    /// <summary>NudgeToZonedTime(sign, duration, isoDateTime, timeZone, calendar, increment, unit, roundingMode)</summary>
    private static DurationNudgeResult NudgeToZonedTime(int sign, InternalDuration duration, IsoDateTime isoDateTime, TemporalTimeZone timeZone, string calendar, long increment, TemporalUnit unit, TemporalRoundingMode roundingMode)
    {
        var start = CalendarDateAdd(calendar, isoDateTime.Date, duration.Date, TemporalOverflow.Constrain);
        var startDateTime = new IsoDateTime(start, isoDateTime.Time);
        var endDate = AddDaysToIsoDate(start, sign);
        var endDateTime = new IsoDateTime(endDate, isoDateTime.Time);
        var startEpochNs = GetEpochNanosecondsFor(timeZone, startDateTime, TemporalDisambiguation.Compatible);
        var endEpochNs = GetEpochNanosecondsFor(timeZone, endDateTime, TemporalDisambiguation.Compatible);
        var daySpan = endEpochNs - startEpochNs;
        var unitLength = (Int128)TemporalMath.UnitLengthNs(unit);
        var roundedTimeDuration = RoundTimeDurationToIncrement(duration.Time, unitLength * increment, roundingMode);
        var beyondDaySpan = roundedTimeDuration - daySpan;
        bool didRoundBeyondDay;
        long dayDelta;
        Int128 nudgedEpochNs;
        if (Int128.Sign(beyondDaySpan) != -sign)
        {
            didRoundBeyondDay = true;
            dayDelta = sign;
            roundedTimeDuration = RoundTimeDurationToIncrement(beyondDaySpan, unitLength * increment, roundingMode);
            nudgedEpochNs = roundedTimeDuration + endEpochNs;
        }
        else
        {
            didRoundBeyondDay = false;
            dayDelta = 0;
            nudgedEpochNs = roundedTimeDuration + startEpochNs;
        }

        var dateDuration = AdjustDateDurationRecord(duration.Date, duration.Date.Days + dayDelta);
        return new DurationNudgeResult(new InternalDuration(dateDuration, roundedTimeDuration), nudgedEpochNs, didRoundBeyondDay);
    }

    /// <summary>NudgeToDayOrTime(duration, destEpochNs, largestUnit, increment, smallestUnit, roundingMode)</summary>
    private static DurationNudgeResult NudgeToDayOrTime(InternalDuration duration, Int128 destEpochNs, TemporalUnit largestUnit, long increment, TemporalUnit smallestUnit, TemporalRoundingMode roundingMode)
    {
        var timeDuration = Add24HourDaysToTimeDuration(duration.Time, duration.Date.Days);
        var unitLength = (Int128)TemporalMath.UnitLengthNs(smallestUnit);
        var roundedTime = RoundTimeDurationToIncrement(timeDuration, unitLength * increment, roundingMode);
        var diffTime = roundedTime - timeDuration;
        var wholeDays = (long)(timeDuration / TemporalMath.NsPerDay);
        var roundedWholeDays = (long)(roundedTime / TemporalMath.NsPerDay);
        var dayDelta = roundedWholeDays - wholeDays;
        var dayDeltaSign = Math.Sign(dayDelta);
        var didExpandDays = dayDeltaSign == Int128.Sign(timeDuration);
        var nudgedEpochNs = diffTime + destEpochNs;
        long days = 0;
        var remainder = roundedTime;
        if (IsDateUnit(largestUnit))
        {
            days = roundedWholeDays;
            remainder = roundedTime - ((Int128)roundedWholeDays * TemporalMath.NsPerDay);
        }

        var dateDuration = AdjustDateDurationRecord(duration.Date, days);
        return new DurationNudgeResult(new InternalDuration(dateDuration, remainder), nudgedEpochNs, didExpandDays);
    }

    /// <summary>BubbleRelativeDuration(sign, duration, nudgedEpochNs, isoDateTime, timeZone, calendar, largestUnit, smallestUnit)</summary>
    private static InternalDuration BubbleRelativeDuration(int sign, InternalDuration duration, Int128 nudgedEpochNs, IsoDateTime isoDateTime, TemporalTimeZone? timeZone, string calendar, TemporalUnit largestUnit, TemporalUnit smallestUnit)
    {
        if (smallestUnit == largestUnit)
            return duration;

        var unitIndex = (int)smallestUnit - 1;
        var done = false;
        while (unitIndex >= (int)largestUnit && !done)
        {
            var unit = (TemporalUnit)unitIndex;
            if (unit != TemporalUnit.Week || largestUnit == TemporalUnit.Week)
            {
                DateDuration endDuration;
                if (unit == TemporalUnit.Year)
                {
                    endDuration = CreateDateDurationRecord(duration.Date.Years + sign, 0, 0, 0);
                }
                else if (unit == TemporalUnit.Month)
                {
                    endDuration = AdjustDateDurationRecord(duration.Date, 0, 0, duration.Date.Months + sign);
                }
                else
                {
                    endDuration = AdjustDateDurationRecord(duration.Date, 0, duration.Date.Weeks + sign);
                }

                var end = CalendarDateAdd(calendar, isoDateTime.Date, endDuration, TemporalOverflow.Constrain);
                var endEpochNs = EpochNanosecondsForDateTime(new IsoDateTime(end, isoDateTime.Time), timeZone);
                var beyondEndSign = Int128.Sign(nudgedEpochNs - endEpochNs);
                if (beyondEndSign != -sign)
                {
                    duration = new InternalDuration(endDuration, 0);
                }
                else
                {
                    done = true;
                }
            }

            unitIndex--;
        }

        return duration;
    }

    /// <summary>RoundRelativeDuration(duration, originEpochNs, destEpochNs, isoDateTime, timeZone, calendar, largestUnit, increment, smallestUnit, roundingMode)</summary>
    public static InternalDuration RoundRelativeDuration(InternalDuration duration, Int128 originEpochNs, Int128 destEpochNs, IsoDateTime isoDateTime, TemporalTimeZone? timeZone, string calendar, TemporalUnit largestUnit, long increment, TemporalUnit smallestUnit, TemporalRoundingMode roundingMode)
    {
        var irregularLengthUnit = IsCalendarUnit(smallestUnit) || (timeZone is not null && smallestUnit == TemporalUnit.Day);
        var sign = duration.Sign < 0 ? -1 : 1;
        DurationNudgeResult nudgeResult;
        if (irregularLengthUnit)
        {
            nudgeResult = NudgeToCalendarUnit(sign, duration, originEpochNs, destEpochNs, isoDateTime, timeZone, calendar, increment, smallestUnit, roundingMode).NudgeResult;
        }
        else if (timeZone is not null)
        {
            nudgeResult = NudgeToZonedTime(sign, duration, isoDateTime, timeZone, calendar, increment, smallestUnit, roundingMode);
        }
        else
        {
            nudgeResult = NudgeToDayOrTime(duration, destEpochNs, largestUnit, increment, smallestUnit, roundingMode);
        }

        duration = nudgeResult.Duration;
        if (nudgeResult.DidExpandCalendarUnit && smallestUnit != TemporalUnit.Week)
        {
            var startUnit = LargerOfTwoTemporalUnits(smallestUnit, TemporalUnit.Day);
            duration = BubbleRelativeDuration(sign, duration, nudgeResult.NudgedEpochNs, isoDateTime, timeZone, calendar, largestUnit, startUnit);
        }

        return duration;
    }

    /// <summary>TotalRelativeDuration(duration, originEpochNs, destEpochNs, isoDateTime, timeZone, calendar, unit)</summary>
    public static double TotalRelativeDuration(InternalDuration duration, Int128 originEpochNs, Int128 destEpochNs, IsoDateTime isoDateTime, TemporalTimeZone? timeZone, string calendar, TemporalUnit unit)
    {
        if (IsCalendarUnit(unit) || (timeZone is not null && unit == TemporalUnit.Day))
        {
            var sign = duration.Sign < 0 ? -1 : 1;
            var record = NudgeToCalendarUnit(sign, duration, originEpochNs, destEpochNs, isoDateTime, timeZone, calendar, 1, unit, TemporalRoundingMode.Trunc);
            return TemporalMath.RationalToDouble(record.TotalNumerator, record.TotalDenominator);
        }

        var timeDuration = Add24HourDaysToTimeDuration(duration.Time, duration.Date.Days);
        return TotalTimeDuration(timeDuration, unit);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Differences
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>DifferencePlainDateTimeWithRounding(isoDateTime1, isoDateTime2, calendar, largestUnit, roundingIncrement, smallestUnit, roundingMode)</summary>
    public static InternalDuration DifferencePlainDateTimeWithRounding(IsoDateTime isoDateTime1, IsoDateTime isoDateTime2, string calendar, TemporalUnit largestUnit, long roundingIncrement, TemporalUnit smallestUnit, TemporalRoundingMode roundingMode)
    {
        if (CompareIsoDateTime(isoDateTime1, isoDateTime2) == 0)
            return default;

        if (!IsoDateTimeWithinLimits(isoDateTime1) || !IsoDateTimeWithinLimits(isoDateTime2))
            return ThrowHelper.ThrowRangeError<InternalDuration>("The date and time is outside the range of Temporal");

        var diff = DifferenceIsoDateTime(isoDateTime1, isoDateTime2, calendar, largestUnit);
        if (smallestUnit == TemporalUnit.Nanosecond && roundingIncrement == 1)
            return diff;

        var originEpochNs = GetUtcEpochNanoseconds(isoDateTime1);
        var destEpochNs = GetUtcEpochNanoseconds(isoDateTime2);
        return RoundRelativeDuration(diff, originEpochNs, destEpochNs, isoDateTime1, timeZone: null, calendar, largestUnit, roundingIncrement, smallestUnit, roundingMode);
    }

    /// <summary>DifferencePlainDateTimeWithTotal(isoDateTime1, isoDateTime2, calendar, unit)</summary>
    public static double DifferencePlainDateTimeWithTotal(IsoDateTime isoDateTime1, IsoDateTime isoDateTime2, string calendar, TemporalUnit unit)
    {
        if (CompareIsoDateTime(isoDateTime1, isoDateTime2) == 0)
            return 0;

        if (!IsoDateTimeWithinLimits(isoDateTime1) || !IsoDateTimeWithinLimits(isoDateTime2))
            return ThrowHelper.ThrowRangeError<double>("The date and time is outside the range of Temporal");

        var diff = DifferenceIsoDateTime(isoDateTime1, isoDateTime2, calendar, unit);
        if (unit == TemporalUnit.Nanosecond)
            return TemporalMath.ToDouble(diff.Time);

        var originEpochNs = GetUtcEpochNanoseconds(isoDateTime1);
        var destEpochNs = GetUtcEpochNanoseconds(isoDateTime2);
        return TotalRelativeDuration(diff, originEpochNs, destEpochNs, isoDateTime1, timeZone: null, calendar, unit);
    }

    /// <summary>AddInstant(epochNanoseconds, timeDuration)</summary>
    public static Int128 AddInstant(Int128 epochNanoseconds, Int128 timeDuration)
    {
        var result = epochNanoseconds + timeDuration;
        if (!IsValidEpochNanoseconds(result))
            return ThrowHelper.ThrowRangeError<Int128>("The instant is outside the range of Temporal.Instant");

        return result;
    }

    /// <summary>DifferenceInstant(ns1, ns2, roundingIncrement, smallestUnit, roundingMode)</summary>
    public static InternalDuration DifferenceInstant(Int128 ns1, Int128 ns2, long roundingIncrement, TemporalUnit smallestUnit, TemporalRoundingMode roundingMode)
    {
        var timeDuration = ns2 - ns1;
        timeDuration = RoundTimeDuration(timeDuration, roundingIncrement, smallestUnit, roundingMode);
        return new InternalDuration(default, timeDuration);
    }

    /// <summary>AddZonedDateTime(epochNanoseconds, timeZone, calendar, duration, overflow)</summary>
    public static Int128 AddZonedDateTime(Int128 epochNanoseconds, TemporalTimeZone timeZone, string calendar, InternalDuration duration, TemporalOverflow overflow)
    {
        if (duration.Date.Sign == 0)
            return AddInstant(epochNanoseconds, duration.Time);

        var isoDateTime = GetIsoDateTimeFor(timeZone, epochNanoseconds);
        var addedDate = CalendarDateAdd(calendar, isoDateTime.Date, duration.Date, overflow);
        var intermediateDateTime = new IsoDateTime(addedDate, isoDateTime.Time);
        if (!IsoDateTimeWithinLimits(intermediateDateTime))
            return ThrowHelper.ThrowRangeError<Int128>("The date and time is outside the range of Temporal");

        var intermediateNs = GetEpochNanosecondsFor(timeZone, intermediateDateTime, TemporalDisambiguation.Compatible);
        return AddInstant(intermediateNs, duration.Time);
    }

    /// <summary>DifferenceZonedDateTime(ns1, ns2, timeZone, calendar, largestUnit)</summary>
    public static InternalDuration DifferenceZonedDateTime(Int128 ns1, Int128 ns2, TemporalTimeZone timeZone, string calendar, TemporalUnit largestUnit)
    {
        if (ns1 == ns2)
            return default;

        var startDateTime = GetIsoDateTimeFor(timeZone, ns1);
        var endDateTime = GetIsoDateTimeFor(timeZone, ns2);
        if (CompareIsoDate(startDateTime.Date, endDateTime.Date) == 0)
            return new InternalDuration(default, ns2 - ns1);

        var sign = ns2 - ns1 < 0 ? 1 : -1;
        var maxDayCorrection = sign == -1 ? 2 : 1;
        var dayCorrection = 0;
        var timeDuration = DifferenceTime(startDateTime.Time, endDateTime.Time);
        if (Int128.Sign(timeDuration) == sign)
        {
            dayCorrection++;
        }

        var success = false;
        var intermediateDateTime = default(IsoDateTime);
        while (dayCorrection <= maxDayCorrection && !success)
        {
            var intermediateDate = AddDaysToIsoDate(endDateTime.Date, dayCorrection * sign);
            intermediateDateTime = new IsoDateTime(intermediateDate, startDateTime.Time);
            var intermediateNs = GetEpochNanosecondsFor(timeZone, intermediateDateTime, TemporalDisambiguation.Compatible);
            timeDuration = ns2 - intermediateNs;
            var timeSign = Int128.Sign(timeDuration);
            if (sign != timeSign)
            {
                success = true;
            }

            dayCorrection++;
        }

        var dateLargestUnit = LargerOfTwoTemporalUnits(largestUnit, TemporalUnit.Day);
        var dateDifference = CalendarDateUntil(calendar, startDateTime.Date, intermediateDateTime.Date, dateLargestUnit);
        return new InternalDuration(dateDifference, timeDuration);
    }

    /// <summary>DifferenceZonedDateTimeWithRounding(ns1, ns2, timeZone, calendar, largestUnit, roundingIncrement, smallestUnit, roundingMode)</summary>
    public static InternalDuration DifferenceZonedDateTimeWithRounding(Int128 ns1, Int128 ns2, TemporalTimeZone timeZone, string calendar, TemporalUnit largestUnit, long roundingIncrement, TemporalUnit smallestUnit, TemporalRoundingMode roundingMode)
    {
        if (!IsDateUnit(largestUnit))
            return DifferenceInstant(ns1, ns2, roundingIncrement, smallestUnit, roundingMode);

        var difference = DifferenceZonedDateTime(ns1, ns2, timeZone, calendar, largestUnit);
        if (smallestUnit == TemporalUnit.Nanosecond && roundingIncrement == 1)
            return difference;

        var dateTime = GetIsoDateTimeFor(timeZone, ns1);
        return RoundRelativeDuration(difference, ns1, ns2, dateTime, timeZone, calendar, largestUnit, roundingIncrement, smallestUnit, roundingMode);
    }

    /// <summary>DifferenceZonedDateTimeWithTotal(ns1, ns2, timeZone, calendar, unit)</summary>
    public static double DifferenceZonedDateTimeWithTotal(Int128 ns1, Int128 ns2, TemporalTimeZone timeZone, string calendar, TemporalUnit unit)
    {
        if (!IsDateUnit(unit))
            return TotalTimeDuration(ns2 - ns1, unit);

        var difference = DifferenceZonedDateTime(ns1, ns2, timeZone, calendar, unit);
        var dateTime = GetIsoDateTimeFor(timeZone, ns1);
        return TotalRelativeDuration(difference, ns1, ns2, dateTime, timeZone, calendar, unit);
    }
}
