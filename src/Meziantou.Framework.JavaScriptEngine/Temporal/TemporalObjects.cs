using System.Runtime.InteropServices;

namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>A Temporal.PlainDate ([[InitializedTemporalDate]]).</summary>
internal sealed class JsPlainDate(JsObject? prototype, IsoDate isoDate, string calendar) : JsObject(prototype, ObjectClass.Temporal)
{
    public IsoDate IsoDate { get; } = isoDate;

    public string Calendar { get; } = calendar;
}

/// <summary>A Temporal.PlainTime ([[InitializedTemporalTime]]).</summary>
internal sealed class JsPlainTime(JsObject? prototype, TimeRecord time) : JsObject(prototype, ObjectClass.Temporal)
{
    public TimeRecord Time { get; } = time;
}

/// <summary>A Temporal.PlainDateTime ([[InitializedTemporalDateTime]]).</summary>
internal sealed class JsPlainDateTime(JsObject? prototype, IsoDateTime isoDateTime, string calendar) : JsObject(prototype, ObjectClass.Temporal)
{
    public IsoDateTime IsoDateTime { get; } = isoDateTime;

    public string Calendar { get; } = calendar;
}

/// <summary>A Temporal.PlainYearMonth ([[InitializedTemporalYearMonth]]).</summary>
internal sealed class JsPlainYearMonth(JsObject? prototype, IsoDate isoDate, string calendar) : JsObject(prototype, ObjectClass.Temporal)
{
    public IsoDate IsoDate { get; } = isoDate;

    public string Calendar { get; } = calendar;
}

/// <summary>A Temporal.PlainMonthDay ([[InitializedTemporalMonthDay]]).</summary>
internal sealed class JsPlainMonthDay(JsObject? prototype, IsoDate isoDate, string calendar) : JsObject(prototype, ObjectClass.Temporal)
{
    public IsoDate IsoDate { get; } = isoDate;

    public string Calendar { get; } = calendar;
}

/// <summary>A Temporal.Instant ([[InitializedTemporalInstant]]).</summary>
internal sealed class JsInstant(JsObject? prototype, Int128 epochNanoseconds) : JsObject(prototype, ObjectClass.Temporal)
{
    public Int128 EpochNanoseconds { get; } = epochNanoseconds;
}

/// <summary>A Temporal.ZonedDateTime ([[InitializedTemporalZonedDateTime]]).</summary>
internal sealed class JsZonedDateTime(JsObject? prototype, Int128 epochNanoseconds, TemporalTimeZone timeZone, string calendar) : JsObject(prototype, ObjectClass.Temporal)
{
    public Int128 EpochNanoseconds { get; } = epochNanoseconds;

    public TemporalTimeZone TimeZone { get; } = timeZone;

    public string Calendar { get; } = calendar;
}

/// <summary>A Temporal.Duration ([[InitializedTemporalDuration]]): each field is a float64-representable integer.</summary>
internal sealed class JsDuration : JsObject
{
    public JsDuration(JsObject? prototype, double years, double months, double weeks, double days, double hours, double minutes, double seconds, double milliseconds, double microseconds, double nanoseconds)
        : base(prototype, ObjectClass.Temporal)
    {
        // +0 instead of -0
        Years = years + 0.0;
        Months = months + 0.0;
        Weeks = weeks + 0.0;
        Days = days + 0.0;
        Hours = hours + 0.0;
        Minutes = minutes + 0.0;
        Seconds = seconds + 0.0;
        Milliseconds = milliseconds + 0.0;
        Microseconds = microseconds + 0.0;
        Nanoseconds = nanoseconds + 0.0;
    }

    public double Years { get; }

    public double Months { get; }

    public double Weeks { get; }

    public double Days { get; }

    public double Hours { get; }

    public double Minutes { get; }

    public double Seconds { get; }

    public double Milliseconds { get; }

    public double Microseconds { get; }

    public double Nanoseconds { get; }
}

/// <summary>The relativeTo option (GetTemporalRelativeToOption).</summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct RelativeToRecord(JsPlainDate? PlainRelativeTo, JsZonedDateTime? ZonedRelativeTo);

/// <summary>The fields of a time-like object (TemporalTimeLike Record): NaN is unset.</summary>
[StructLayout(LayoutKind.Auto)]
internal struct TemporalTimeLike
{
    public double Hour;
    public double Minute;
    public double Second;
    public double Millisecond;
    public double Microsecond;
    public double Nanosecond;
}

/// <summary>A partial Duration Record: null is undefined.</summary>
[StructLayout(LayoutKind.Auto)]
internal struct PartialDuration
{
    public double? Years;
    public double? Months;
    public double? Weeks;
    public double? Days;
    public double? Hours;
    public double? Minutes;
    public double? Seconds;
    public double? Milliseconds;
    public double? Microseconds;
    public double? Nanoseconds;
}
