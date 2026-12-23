using System.Numerics;

namespace Meziantou.Framework.Temporal.Core;

internal static partial class TemporalOperations
{
    /// <summary>CreateTemporalDuration(years, months, weeks, days, hours, minutes, seconds, milliseconds, microseconds, nanoseconds, newTarget)</summary>
    public static JsDuration CreateTemporalDuration(double years, double months, double weeks, double days, double hours, double minutes, double seconds, double milliseconds, double microseconds, double nanoseconds, JsObject? newTarget = null)
    {
        if (!IsValidDuration(years, months, weeks, days, hours, minutes, seconds, milliseconds, microseconds, nanoseconds))
            return ThrowHelper.ThrowRangeError<JsDuration>("The duration is not valid");

        return new JsDuration(GetPrototype(newTarget, i => i.TemporalDurationPrototype), years, months, weeks, days, hours, minutes, seconds, milliseconds, microseconds, nanoseconds);
    }

    public static JsDuration CreateZeroDuration() => CreateTemporalDuration(0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

    /// <summary>CreateNegatedTemporalDuration(duration)</summary>
    public static JsDuration CreateNegatedTemporalDuration(JsDuration duration)
    {
        return CreateTemporalDuration(-duration.Years, -duration.Months, -duration.Weeks, -duration.Days, -duration.Hours, -duration.Minutes, -duration.Seconds, -duration.Milliseconds, -duration.Microseconds, -duration.Nanoseconds);
    }

    /// <summary>DurationSign(duration)</summary>
    public static int DurationSign(JsDuration duration)
    {
        ReadOnlySpan<double> values = [duration.Years, duration.Months, duration.Weeks, duration.Days, duration.Hours, duration.Minutes, duration.Seconds, duration.Milliseconds, duration.Microseconds, duration.Nanoseconds];
        foreach (var value in values)
        {
            if (value < 0)
                return -1;

            if (value > 0)
                return 1;
        }

        return 0;
    }

    /// <summary>DefaultTemporalLargestUnit(duration)</summary>
    public static TemporalUnit DefaultTemporalLargestUnit(JsDuration duration)
    {
        if (duration.Years != 0)
            return TemporalUnit.Year;

        if (duration.Months != 0)
            return TemporalUnit.Month;

        if (duration.Weeks != 0)
            return TemporalUnit.Week;

        if (duration.Days != 0)
            return TemporalUnit.Day;

        if (duration.Hours != 0)
            return TemporalUnit.Hour;

        if (duration.Minutes != 0)
            return TemporalUnit.Minute;

        if (duration.Seconds != 0)
            return TemporalUnit.Second;

        if (duration.Milliseconds != 0)
            return TemporalUnit.Millisecond;

        if (duration.Microseconds != 0)
            return TemporalUnit.Microsecond;

        return TemporalUnit.Nanosecond;
    }

    /// <summary>ToTemporalPartialDurationRecord(temporalDurationLike)</summary>
    public static PartialDuration ToTemporalPartialDurationRecord(JsValue temporalDurationLike)
    {
        if (temporalDurationLike.Cell is not JsObject obj)
            return ThrowHelper.ThrowTypeError<PartialDuration>("The duration must be an object");

        var result = default(PartialDuration);
        result.Days = Read(obj, "days");
        result.Hours = Read(obj, "hours");
        result.Microseconds = Read(obj, "microseconds");
        result.Milliseconds = Read(obj, "milliseconds");
        result.Minutes = Read(obj, "minutes");
        result.Months = Read(obj, "months");
        result.Nanoseconds = Read(obj, "nanoseconds");
        result.Seconds = Read(obj, "seconds");
        result.Weeks = Read(obj, "weeks");
        result.Years = Read(obj, "years");
        if (result.Years is null && result.Months is null && result.Weeks is null && result.Days is null && result.Hours is null && result.Minutes is null && result.Seconds is null && result.Milliseconds is null && result.Microseconds is null && result.Nanoseconds is null)
            return ThrowHelper.ThrowTypeError<PartialDuration>("The duration object must have at least one duration property");

        return result;

        static double? Read(JsObject obj, string property)
        {
            var value = obj.Get(property);
            if (value.IsUndefined)
                return null;

            return ToIntegerIfIntegral(value);
        }
    }

    /// <summary>ToTemporalDuration(item)</summary>
    public static JsDuration ToTemporalDuration(JsValue item)
    {
        if (item.Cell is JsDuration duration)
            return CreateTemporalDuration(duration.Years, duration.Months, duration.Weeks, duration.Days, duration.Hours, duration.Minutes, duration.Seconds, duration.Milliseconds, duration.Microseconds, duration.Nanoseconds);

        if (item.Cell is not JsObject)
        {
            if (item.Cell is not JsString str)
                return ThrowHelper.ThrowTypeError<JsDuration>("The value cannot be converted to a Temporal.Duration");

            return ParseTemporalDurationString(str.ToString());
        }

        var partial = ToTemporalPartialDurationRecord(item);
        return CreateTemporalDuration(partial.Years ?? 0, partial.Months ?? 0, partial.Weeks ?? 0, partial.Days ?? 0, partial.Hours ?? 0, partial.Minutes ?? 0, partial.Seconds ?? 0, partial.Milliseconds ?? 0, partial.Microseconds ?? 0, partial.Nanoseconds ?? 0);
    }

    /// <summary>ParseTemporalDurationString(isoString)</summary>
    public static JsDuration ParseTemporalDurationString(string isoString)
    {
        JsEngine.CountCurrentLongWork(isoString.Length);
        if (!TemporalParser.TryParseDuration(isoString, out var parts))
            return ThrowHelper.ThrowRangeError<JsDuration>("The duration '" + isoString + "' is not valid");

        var yearsMV = DigitsToInteger(parts.Years);
        var monthsMV = DigitsToInteger(parts.Months);
        var weeksMV = DigitsToInteger(parts.Weeks);
        var daysMV = DigitsToInteger(parts.Days);
        var hoursMV = DigitsToInteger(parts.Hours);

        // The fractional part of the smallest unit, in nanoseconds (exact: the units are multiples of 10^9 ns)
        double minutesMV;
        double secondsMV;
        long fractionNanoseconds;
        if (parts.FractionalHours.Length > 0)
        {
            fractionNanoseconds = FractionToNanoseconds(parts.FractionalHours, 3_600_000_000_000);
            minutesMV = fractionNanoseconds / 60_000_000_000;
            fractionNanoseconds %= 60_000_000_000;
            secondsMV = fractionNanoseconds / 1_000_000_000;
            fractionNanoseconds %= 1_000_000_000;
        }
        else
        {
            minutesMV = DigitsToInteger(parts.Minutes);
            if (parts.FractionalMinutes.Length > 0)
            {
                fractionNanoseconds = FractionToNanoseconds(parts.FractionalMinutes, 60_000_000_000);
                secondsMV = fractionNanoseconds / 1_000_000_000;
                fractionNanoseconds %= 1_000_000_000;
            }
            else
            {
                secondsMV = DigitsToInteger(parts.Seconds);
                fractionNanoseconds = parts.FractionalSeconds.Length > 0 ? FractionToNanoseconds(parts.FractionalSeconds, 1_000_000_000) : 0;
            }
        }

        var millisecondsMV = fractionNanoseconds / 1_000_000;
        var microsecondsMV = fractionNanoseconds / 1000 % 1000;
        var nanosecondsMV = fractionNanoseconds % 1000;
        var factor = parts.Negative ? -1 : 1;
        return CreateTemporalDuration(yearsMV * factor, monthsMV * factor, weeksMV * factor, daysMV * factor, hoursMV * factor, minutesMV * factor, secondsMV * factor, millisecondsMV * factor, microsecondsMV * factor, nanosecondsMV * factor);

        static double DigitsToInteger(string digits)
        {
            // ToIntegerWithTruncation(the empty String) = 0
            if (digits.Length == 0)
                return 0;

            var number = NumberParsing.StringToNumber(digits);
            if (!double.IsFinite(number))
                return ThrowHelper.ThrowRangeError<double>("The duration value " + digits + " is too large");

            return number;
        }

        static long FractionToNanoseconds(string fraction, long unitNanoseconds)
        {
            // fraction is the separator followed by 1 to 9 digits
            long digits = 0;
            long scale = 1;
            for (var i = 1; i < fraction.Length; i++)
            {
                digits = (digits * 10) + (fraction[i] - '0');
                scale *= 10;
            }

            return (long)((Int128)digits * unitNanoseconds / scale);
        }
    }

    /// <summary>ToInternalDurationRecord(duration)</summary>
    public static InternalDuration ToInternalDurationRecord(JsDuration duration)
    {
        var dateDuration = new DateDuration((long)duration.Years, (long)duration.Months, (long)duration.Weeks, (long)duration.Days);
        var timeDuration = TimeDurationFromComponents(duration.Hours, duration.Minutes, duration.Seconds, duration.Milliseconds, duration.Microseconds, duration.Nanoseconds);
        return new InternalDuration(dateDuration, timeDuration);
    }

    /// <summary>ToInternalDurationRecordWith24HourDays(duration)</summary>
    public static InternalDuration ToInternalDurationRecordWith24HourDays(JsDuration duration)
    {
        var timeDuration = TimeDurationFromComponents(duration.Hours, duration.Minutes, duration.Seconds, duration.Milliseconds, duration.Microseconds, duration.Nanoseconds);
        timeDuration = Add24HourDaysToTimeDuration(timeDuration, (long)duration.Days);
        var dateDuration = new DateDuration((long)duration.Years, (long)duration.Months, (long)duration.Weeks, 0);
        return new InternalDuration(dateDuration, timeDuration);
    }

    /// <summary>ToDateDurationRecordWithoutTime(duration)</summary>
    public static DateDuration ToDateDurationRecordWithoutTime(JsDuration duration)
    {
        var internalDuration = ToInternalDurationRecordWith24HourDays(duration);
        var days = (long)(internalDuration.Time / TemporalMath.NsPerDay);
        return CreateDateDurationRecord(internalDuration.Date.Years, internalDuration.Date.Months, internalDuration.Date.Weeks, days);
    }

    /// <summary>TemporalDurationFromInternal(internalDuration, largestUnit)</summary>
    public static JsDuration TemporalDurationFromInternal(InternalDuration internalDuration, TemporalUnit largestUnit)
    {
        Int128 days = 0, hours = 0, minutes = 0, seconds = 0, milliseconds = 0, microseconds = 0;
        var sign = Int128.Sign(internalDuration.Time);
        var nanoseconds = Int128.Abs(internalDuration.Time);
        if (largestUnit <= TemporalUnit.Second)
        {
            microseconds = nanoseconds / 1000;
            nanoseconds %= 1000;
            milliseconds = microseconds / 1000;
            microseconds %= 1000;
            seconds = milliseconds / 1000;
            milliseconds %= 1000;
            if (largestUnit <= TemporalUnit.Minute)
            {
                minutes = seconds / 60;
                seconds %= 60;
                if (largestUnit <= TemporalUnit.Hour)
                {
                    hours = minutes / 60;
                    minutes %= 60;
                    if (largestUnit <= TemporalUnit.Day)
                    {
                        days = hours / 24;
                        hours %= 24;
                    }
                }
            }
        }
        else if (largestUnit == TemporalUnit.Millisecond)
        {
            microseconds = nanoseconds / 1000;
            nanoseconds %= 1000;
            milliseconds = microseconds / 1000;
            microseconds %= 1000;
        }
        else if (largestUnit == TemporalUnit.Microsecond)
        {
            microseconds = nanoseconds / 1000;
            nanoseconds %= 1000;
        }

        var date = internalDuration.Date;
        return CreateTemporalDuration(
            date.Years,
            date.Months,
            date.Weeks,
            TemporalMath.ToDouble(date.Days + (days * sign)),
            TemporalMath.ToDouble(hours * sign),
            TemporalMath.ToDouble(minutes * sign),
            TemporalMath.ToDouble(seconds * sign),
            TemporalMath.ToDouble(milliseconds * sign),
            TemporalMath.ToDouble(microseconds * sign),
            TemporalMath.ToDouble(nanoseconds * sign));
    }

    public static long DateDurationDays(DateDuration dateDuration, JsPlainDate plainRelativeTo) => DateDurationDays(dateDuration, plainRelativeTo.IsoDate, plainRelativeTo.Calendar);

    // ------------------------------------------------------------------------------------------------------------------
    // Formatting and arithmetic of Temporal.Duration
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>TemporalDurationToString(duration, precision)</summary>
    public static string TemporalDurationToString(JsDuration duration, int precision)
    {
        var sign = DurationSign(duration);
        var sb = new StringBuilder(32);
        if (sign < 0)
        {
            sb.Append('-');
        }

        sb.Append('P');
        AppendComponent(sb, duration.Years, 'Y');
        AppendComponent(sb, duration.Months, 'M');
        AppendComponent(sb, duration.Weeks, 'W');
        AppendComponent(sb, duration.Days, 'D');

        var timePart = new StringBuilder(32);
        AppendComponent(timePart, duration.Hours, 'H');
        AppendComponent(timePart, duration.Minutes, 'M');
        var zeroMinutesAndHigher = DefaultTemporalLargestUnit(duration) >= TemporalUnit.Second;
        var secondsDuration = TimeDurationFromComponents(0, 0, duration.Seconds, duration.Milliseconds, duration.Microseconds, duration.Nanoseconds);
        if (secondsDuration != 0 || zeroMinutesAndHigher || precision != PrecisionAuto)
        {
            var secondsPart = Int128.Abs(secondsDuration / 1_000_000_000);
            var subSeconds = (int)Int128.Abs(secondsDuration % 1_000_000_000);
            timePart.Append(secondsPart.ToString(System.Globalization.CultureInfo.InvariantCulture));
            AppendFractionalSeconds(timePart, subSeconds, precision);
            timePart.Append('S');
        }

        if (timePart.Length > 0)
        {
            sb.Append('T').Append(timePart);
        }

        return sb.ToString();

        static void AppendComponent(StringBuilder sb, double value, char designator)
        {
            if (value != 0)
            {
                sb.Append(TemporalMath.FormatInteger(Math.Abs(value))).Append(designator);
            }
        }
    }

    /// <summary>AddDurations(operation, duration, other)</summary>
    public static JsDuration AddDurations(bool subtract, JsDuration duration, JsValue otherValue)
    {
        var other = ToTemporalDuration(otherValue);
        if (subtract)
        {
            other = CreateNegatedTemporalDuration(other);
        }

        var largestUnit1 = DefaultTemporalLargestUnit(duration);
        var largestUnit2 = DefaultTemporalLargestUnit(other);
        var largestUnit = LargerOfTwoTemporalUnits(largestUnit1, largestUnit2);
        if (IsCalendarUnit(largestUnit))
            return ThrowHelper.ThrowRangeError<JsDuration>("Durations with years, months or weeks cannot be added without a relativeTo");

        var d1 = ToInternalDurationRecordWith24HourDays(duration);
        var d2 = ToInternalDurationRecordWith24HourDays(other);
        var timeResult = AddTimeDuration(d1.Time, d2.Time);
        return TemporalDurationFromInternal(new InternalDuration(default, timeResult), largestUnit);
    }
}
