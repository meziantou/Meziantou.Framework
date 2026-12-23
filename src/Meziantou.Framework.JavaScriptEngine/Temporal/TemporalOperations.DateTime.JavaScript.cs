namespace Meziantou.Framework.Temporal.Core;

internal static partial class TemporalOperations
{
    public static string TemporalDateToString(JsPlainDate temporalDate, ShowCalendarOption showCalendar) => TemporalDateToString(temporalDate.IsoDate, temporalDate.Calendar, showCalendar);

    public static string TemporalYearMonthToString(JsPlainYearMonth yearMonth, ShowCalendarOption showCalendar) => TemporalYearMonthToString(yearMonth.IsoDate, yearMonth.Calendar, showCalendar);

    public static string TemporalMonthDayToString(JsPlainMonthDay monthDay, ShowCalendarOption showCalendar) => TemporalMonthDayToString(monthDay.IsoDate, monthDay.Calendar, showCalendar);

    public static string TemporalZonedDateTimeToString(JsZonedDateTime zonedDateTime, int precision, ShowCalendarOption showCalendar, ShowTimeZoneOption showTimeZone, bool showOffset, long increment = 1, TemporalUnit unit = TemporalUnit.Nanosecond, TemporalRoundingMode roundingMode = TemporalRoundingMode.Trunc)
        => TemporalZonedDateTimeToString(zonedDateTime.EpochNanoseconds, zonedDateTime.TimeZone, zonedDateTime.Calendar, precision, showCalendar, showTimeZone, showOffset, increment, unit, roundingMode);

    // ------------------------------------------------------------------------------------------------------------------
    // Creation
    // ------------------------------------------------------------------------------------------------------------------

    private static JsObject GetPrototype(JsObject? newTarget, Func<Intrinsics, JsObject> intrinsicDefaultPrototype)
    {
        if (newTarget is null)
            return intrinsicDefaultPrototype(CurrentIntrinsics);

        return ObjectOperations.GetPrototypeFromConstructor(newTarget, intrinsicDefaultPrototype);
    }

    /// <summary>ParseISODateTime(isoString, allowedFormats)</summary>
    private static IsoDateTimeParseResult ParseIsoDateTime(JsString isoString, ReadOnlySpan<TemporalParseGoal> goals)
    {
        // Each format reads the string
        JsEngine.CountCurrentLongWork((long)isoString.Length * goals.Length);
        return TemporalParser.ParseIsoDateTime(isoString.ToString(), goals);
    }

    /// <summary>CreateTemporalDate(isoDate, calendar, newTarget)</summary>
    public static JsPlainDate CreateTemporalDate(IsoDate isoDate, string calendar, JsObject? newTarget = null)
    {
        if (!IsoDateWithinLimits(isoDate))
            return ThrowHelper.ThrowRangeError<JsPlainDate>("The date is outside the range of Temporal.PlainDate");

        return new JsPlainDate(GetPrototype(newTarget, i => i.TemporalPlainDatePrototype), isoDate, calendar);
    }

    /// <summary>CreateTemporalTime(time, newTarget)</summary>
    public static JsPlainTime CreateTemporalTime(TimeRecord time, JsObject? newTarget = null) => new(GetPrototype(newTarget, i => i.TemporalPlainTimePrototype), time.WithoutDays());

    /// <summary>CreateTemporalDateTime(isoDateTime, calendar, newTarget)</summary>
    public static JsPlainDateTime CreateTemporalDateTime(IsoDateTime isoDateTime, string calendar, JsObject? newTarget = null)
    {
        if (!IsoDateTimeWithinLimits(isoDateTime))
            return ThrowHelper.ThrowRangeError<JsPlainDateTime>("The date and time is outside the range of Temporal.PlainDateTime");

        return new JsPlainDateTime(GetPrototype(newTarget, i => i.TemporalPlainDateTimePrototype), isoDateTime with { Time = isoDateTime.Time.WithoutDays() }, calendar);
    }

    /// <summary>CreateTemporalYearMonth(isoDate, calendar, newTarget)</summary>
    public static JsPlainYearMonth CreateTemporalYearMonth(IsoDate isoDate, string calendar, JsObject? newTarget = null)
    {
        if (!IsoYearMonthWithinLimits(isoDate))
            return ThrowHelper.ThrowRangeError<JsPlainYearMonth>("The date is outside the range of Temporal.PlainYearMonth");

        return new JsPlainYearMonth(GetPrototype(newTarget, i => i.TemporalPlainYearMonthPrototype), isoDate, calendar);
    }

    /// <summary>CreateTemporalMonthDay(isoDate, calendar, newTarget)</summary>
    public static JsPlainMonthDay CreateTemporalMonthDay(IsoDate isoDate, string calendar, JsObject? newTarget = null)
    {
        if (!IsoDateWithinLimits(isoDate))
            return ThrowHelper.ThrowRangeError<JsPlainMonthDay>("The date is outside the range of Temporal.PlainMonthDay");

        return new JsPlainMonthDay(GetPrototype(newTarget, i => i.TemporalPlainMonthDayPrototype), isoDate, calendar);
    }

    /// <summary>CreateTemporalInstant(epochNanoseconds, newTarget)</summary>
    public static JsInstant CreateTemporalInstant(Int128 epochNanoseconds, JsObject? newTarget = null) => new(GetPrototype(newTarget, i => i.TemporalInstantPrototype), epochNanoseconds);

    /// <summary>CreateTemporalZonedDateTime(epochNanoseconds, timeZone, calendar, newTarget)</summary>
    public static JsZonedDateTime CreateTemporalZonedDateTime(Int128 epochNanoseconds, TemporalTimeZone timeZone, string calendar, JsObject? newTarget = null) => new(GetPrototype(newTarget, i => i.TemporalZonedDateTimePrototype), epochNanoseconds, timeZone, calendar);

    // ------------------------------------------------------------------------------------------------------------------
    // Conversion of values
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>ToTemporalTimeRecord(temporalTimeLike, completeness)</summary>
    public static TemporalTimeLike ToTemporalTimeRecord(JsObject temporalTimeLike, bool partial)
    {
        var initial = partial ? double.NaN : 0;
        var result = new TemporalTimeLike
        {
            Hour = initial,
            Minute = initial,
            Second = initial,
            Millisecond = initial,
            Microsecond = initial,
            Nanosecond = initial,
        };

        var any = false;
        var value = temporalTimeLike.Get("hour");
        if (!value.IsUndefined)
        {
            result.Hour = ToIntegerWithTruncation(value);
            any = true;
        }

        value = temporalTimeLike.Get("microsecond");
        if (!value.IsUndefined)
        {
            result.Microsecond = ToIntegerWithTruncation(value);
            any = true;
        }

        value = temporalTimeLike.Get("millisecond");
        if (!value.IsUndefined)
        {
            result.Millisecond = ToIntegerWithTruncation(value);
            any = true;
        }

        value = temporalTimeLike.Get("minute");
        if (!value.IsUndefined)
        {
            result.Minute = ToIntegerWithTruncation(value);
            any = true;
        }

        value = temporalTimeLike.Get("nanosecond");
        if (!value.IsUndefined)
        {
            result.Nanosecond = ToIntegerWithTruncation(value);
            any = true;
        }

        value = temporalTimeLike.Get("second");
        if (!value.IsUndefined)
        {
            result.Second = ToIntegerWithTruncation(value);
            any = true;
        }

        if (!any)
            return ThrowHelper.ThrowTypeError<TemporalTimeLike>("The object must have at least one time property");

        return result;
    }

    /// <summary>ToTemporalTime(item, options)</summary>
    public static JsPlainTime ToTemporalTime(JsValue item, JsValue options = default)
    {
        TimeRecord result;
        if (item.Cell is JsObject obj)
        {
            switch (obj)
            {
                case JsPlainTime plainTime:
                    GetTemporalOverflowOption(GetOptionsObject(options));
                    return CreateTemporalTime(plainTime.Time);
                case JsPlainDateTime plainDateTime:
                    GetTemporalOverflowOption(GetOptionsObject(options));
                    return CreateTemporalTime(plainDateTime.IsoDateTime.Time);
                case JsZonedDateTime zonedDateTime:
                    {
                        var isoDateTime = GetIsoDateTimeFor(zonedDateTime.TimeZone, zonedDateTime.EpochNanoseconds);
                        GetTemporalOverflowOption(GetOptionsObject(options));
                        return CreateTemporalTime(isoDateTime.Time);
                    }
            }

            var timeLike = ToTemporalTimeRecord(obj, partial: false);
            var overflow = GetTemporalOverflowOption(GetOptionsObject(options));
            result = RegulateTime(timeLike.Hour, timeLike.Minute, timeLike.Second, timeLike.Millisecond, timeLike.Microsecond, timeLike.Nanosecond, overflow);
        }
        else
        {
            if (item.Cell is not JsString str)
                return ThrowHelper.ThrowTypeError<JsPlainTime>("The value cannot be converted to a Temporal.PlainTime");

            var parseResult = ParseIsoDateTime(str, [TemporalParseGoal.Time]);
            result = parseResult.Time;
            GetTemporalOverflowOption(GetOptionsObject(options));
        }

        return CreateTemporalTime(result);
    }

    /// <summary>ToTimeRecordOrMidnight(item)</summary>
    public static TimeRecord ToTimeRecordOrMidnight(JsValue item)
    {
        if (item.IsUndefined)
            return TimeRecord.Midnight;

        return ToTemporalTime(item).Time;
    }

    /// <summary>ToTemporalDate(item, options)</summary>
    public static JsPlainDate ToTemporalDate(JsValue item, JsValue options = default)
    {
        if (item.Cell is JsObject obj)
        {
            switch (obj)
            {
                case JsPlainDate plainDate:
                    GetTemporalOverflowOption(GetOptionsObject(options));
                    return CreateTemporalDate(plainDate.IsoDate, plainDate.Calendar);
                case JsZonedDateTime zonedDateTime:
                    {
                        var isoDateTime = GetIsoDateTimeFor(zonedDateTime.TimeZone, zonedDateTime.EpochNanoseconds);
                        GetTemporalOverflowOption(GetOptionsObject(options));
                        return CreateTemporalDate(isoDateTime.Date, zonedDateTime.Calendar);
                    }

                case JsPlainDateTime plainDateTime:
                    GetTemporalOverflowOption(GetOptionsObject(options));
                    return CreateTemporalDate(plainDateTime.IsoDateTime.Date, plainDateTime.Calendar);
            }

            var calendar = GetTemporalCalendarIdentifierWithIsoDefault(obj);
            var fields = PrepareCalendarFields(calendar, obj, CalendarFieldNames.YearMonthDay, CalendarFieldNames.None, partial: false);
            var overflow = GetTemporalOverflowOption(GetOptionsObject(options));
            var isoDate = CalendarDateFromFields(calendar, fields, overflow);
            return CreateTemporalDate(isoDate, calendar);
        }

        if (item.Cell is not JsString str)
            return ThrowHelper.ThrowTypeError<JsPlainDate>("The value cannot be converted to a Temporal.PlainDate");

        var result = ParseIsoDateTime(str, [TemporalParseGoal.DateTime]);
        var parsedCalendar = CanonicalizeCalendar(result.Calendar ?? IsoCalendar);
        GetTemporalOverflowOption(GetOptionsObject(options));
        return CreateTemporalDate(new IsoDate(result.Year!.Value, result.Month, result.Day), parsedCalendar);
    }

    /// <summary>ToTemporalDateTime(item, options)</summary>
    public static JsPlainDateTime ToTemporalDateTime(JsValue item, JsValue options = default)
    {
        if (item.Cell is JsObject obj)
        {
            switch (obj)
            {
                case JsPlainDateTime plainDateTime:
                    GetTemporalOverflowOption(GetOptionsObject(options));
                    return CreateTemporalDateTime(plainDateTime.IsoDateTime, plainDateTime.Calendar);
                case JsZonedDateTime zonedDateTime:
                    {
                        var isoDateTime = GetIsoDateTimeFor(zonedDateTime.TimeZone, zonedDateTime.EpochNanoseconds);
                        GetTemporalOverflowOption(GetOptionsObject(options));
                        return CreateTemporalDateTime(isoDateTime, zonedDateTime.Calendar);
                    }

                case JsPlainDate plainDate:
                    GetTemporalOverflowOption(GetOptionsObject(options));
                    return CreateTemporalDateTime(new IsoDateTime(plainDate.IsoDate, TimeRecord.Midnight), plainDate.Calendar);
            }

            var calendar = GetTemporalCalendarIdentifierWithIsoDefault(obj);
            var fields = PrepareCalendarFields(calendar, obj, CalendarFieldNames.YearMonthDay | CalendarFieldNames.Time, CalendarFieldNames.None, partial: false);
            var overflow = GetTemporalOverflowOption(GetOptionsObject(options));
            var interpreted = InterpretTemporalDateTimeFields(calendar, fields, overflow);
            return CreateTemporalDateTime(interpreted, calendar);
        }

        if (item.Cell is not JsString str)
            return ThrowHelper.ThrowTypeError<JsPlainDateTime>("The value cannot be converted to a Temporal.PlainDateTime");

        var result = ParseIsoDateTime(str, [TemporalParseGoal.DateTime]);
        var time = result.HasTime ? result.Time : TimeRecord.Midnight;
        var parsedCalendar = CanonicalizeCalendar(result.Calendar ?? IsoCalendar);
        GetTemporalOverflowOption(GetOptionsObject(options));
        return CreateTemporalDateTime(new IsoDateTime(new IsoDate(result.Year!.Value, result.Month, result.Day), time), parsedCalendar);
    }

    /// <summary>ToTemporalYearMonth(item, options)</summary>
    public static JsPlainYearMonth ToTemporalYearMonth(JsValue item, JsValue options = default)
    {
        if (item.Cell is JsObject obj)
        {
            if (obj is JsPlainYearMonth plainYearMonth)
            {
                GetTemporalOverflowOption(GetOptionsObject(options));
                return CreateTemporalYearMonth(plainYearMonth.IsoDate, plainYearMonth.Calendar);
            }

            var calendar = GetTemporalCalendarIdentifierWithIsoDefault(obj);
            var fields = PrepareCalendarFields(calendar, obj, CalendarFieldNames.Year | CalendarFieldNames.Month | CalendarFieldNames.MonthCode, CalendarFieldNames.None, partial: false);
            var overflow = GetTemporalOverflowOption(GetOptionsObject(options));
            var isoDate = CalendarYearMonthFromFields(calendar, fields, overflow);
            return CreateTemporalYearMonth(isoDate, calendar);
        }

        if (item.Cell is not JsString str)
            return ThrowHelper.ThrowTypeError<JsPlainYearMonth>("The value cannot be converted to a Temporal.PlainYearMonth");

        var result = ParseIsoDateTime(str, [TemporalParseGoal.YearMonth]);
        var parsedCalendar = CanonicalizeCalendar(result.Calendar ?? IsoCalendar);
        GetTemporalOverflowOption(GetOptionsObject(options));
        var parsedDate = new IsoDate(result.Year!.Value, result.Month, result.Day);
        if (!IsoYearMonthWithinLimits(parsedDate))
            return ThrowHelper.ThrowRangeError<JsPlainYearMonth>("The date is outside the range of Temporal.PlainYearMonth");

        var resultFields = IsoDateToFields(parsedCalendar, parsedDate, CalendarFieldsType.YearMonth);
        var regulated = CalendarYearMonthFromFields(parsedCalendar, resultFields, TemporalOverflow.Constrain);
        return CreateTemporalYearMonth(regulated, parsedCalendar);
    }

    /// <summary>ToTemporalMonthDay(item, options)</summary>
    public static JsPlainMonthDay ToTemporalMonthDay(JsValue item, JsValue options = default)
    {
        if (item.Cell is JsObject obj)
        {
            if (obj is JsPlainMonthDay plainMonthDay)
            {
                GetTemporalOverflowOption(GetOptionsObject(options));
                return CreateTemporalMonthDay(plainMonthDay.IsoDate, plainMonthDay.Calendar);
            }

            var calendar = GetTemporalCalendarIdentifierWithIsoDefault(obj);
            var fields = PrepareCalendarFields(calendar, obj, CalendarFieldNames.YearMonthDay, CalendarFieldNames.None, partial: false);
            var overflow = GetTemporalOverflowOption(GetOptionsObject(options));
            var isoDate = CalendarMonthDayFromFields(calendar, fields, overflow);
            return CreateTemporalMonthDay(isoDate, calendar);
        }

        if (item.Cell is not JsString str)
            return ThrowHelper.ThrowTypeError<JsPlainMonthDay>("The value cannot be converted to a Temporal.PlainMonthDay");

        var result = ParseIsoDateTime(str, [TemporalParseGoal.MonthDay]);
        var parsedCalendar = CanonicalizeCalendar(result.Calendar ?? IsoCalendar);
        GetTemporalOverflowOption(GetOptionsObject(options));
        if (parsedCalendar == IsoCalendar)
            return CreateTemporalMonthDay(new IsoDate(1972, result.Month, result.Day), parsedCalendar);

        var parsedDate = new IsoDate(result.Year!.Value, result.Month, result.Day);
        if (!IsoDateWithinLimits(parsedDate))
            return ThrowHelper.ThrowRangeError<JsPlainMonthDay>("The date is outside the range of Temporal");

        var resultFields = IsoDateToFields(parsedCalendar, parsedDate, CalendarFieldsType.MonthDay);
        var regulated = CalendarMonthDayFromFields(parsedCalendar, resultFields, TemporalOverflow.Constrain);
        return CreateTemporalMonthDay(regulated, parsedCalendar);
    }

    /// <summary>ToTemporalInstant(item)</summary>
    public static JsInstant ToTemporalInstant(JsValue item)
    {
        if (item.Cell is JsObject obj)
        {
            if (obj is JsInstant instant)
                return CreateTemporalInstant(instant.EpochNanoseconds);

            if (obj is JsZonedDateTime zonedDateTime)
                return CreateTemporalInstant(zonedDateTime.EpochNanoseconds);

            item = JsOperations.ToPrimitive(item, JsOperations.PreferredType.String);
        }

        if (item.Cell is not JsString str)
            return ThrowHelper.ThrowTypeError<JsInstant>("The value cannot be converted to a Temporal.Instant");

        var parsed = ParseIsoDateTime(str, [TemporalParseGoal.Instant]);
        var offsetNanoseconds = parsed.TimeZone.Z ? 0 : ParseDateTimeUtcOffset(parsed.TimeZone.OffsetString!);
        var balanced = BalanceIsoDateTime(new IsoDate(parsed.Year!.Value, parsed.Month, parsed.Day), (Int128)parsed.Time.TotalNanoseconds - offsetNanoseconds);
        CheckIsoDaysRange(balanced.Date);
        var epochNanoseconds = GetUtcEpochNanoseconds(balanced);
        if (!IsValidEpochNanoseconds(epochNanoseconds))
            return ThrowHelper.ThrowRangeError<JsInstant>("The instant is outside the range of Temporal.Instant");

        return CreateTemporalInstant(epochNanoseconds);
    }

    /// <summary>ToTemporalZonedDateTime(item, options)</summary>
    public static JsZonedDateTime ToTemporalZonedDateTime(JsValue item, JsValue options = default)
    {
        var hasUtcDesignator = false;
        var matchBehaviour = MatchBehaviour.MatchExactly;
        TemporalTimeZone timeZone;
        string? offsetString;
        string calendar;
        TemporalDisambiguation disambiguation;
        TemporalOffsetOption offsetOption;
        IsoDate isoDate;
        TimeRecord time;
        var hasTime = true;
        if (item.Cell is JsObject obj)
        {
            if (obj is JsZonedDateTime zonedDateTime)
            {
                var options1 = GetOptionsObject(options);
                GetTemporalDisambiguationOption(options1);
                GetTemporalOffsetOption(options1, TemporalOffsetOption.Reject);
                GetTemporalOverflowOption(options1);
                return CreateTemporalZonedDateTime(zonedDateTime.EpochNanoseconds, zonedDateTime.TimeZone, zonedDateTime.Calendar);
            }

            calendar = GetTemporalCalendarIdentifierWithIsoDefault(obj);
            var fields = PrepareCalendarFields(calendar, obj, CalendarFieldNames.YearMonthDay | CalendarFieldNames.Time | CalendarFieldNames.Offset | CalendarFieldNames.TimeZone, CalendarFieldNames.TimeZone, partial: false);
            timeZone = fields.TimeZone!;
            offsetString = fields.OffsetString;
            var resolvedOptions = GetOptionsObject(options);
            disambiguation = GetTemporalDisambiguationOption(resolvedOptions);
            offsetOption = GetTemporalOffsetOption(resolvedOptions, TemporalOffsetOption.Reject);
            var overflow = GetTemporalOverflowOption(resolvedOptions);
            var result = InterpretTemporalDateTimeFields(calendar, fields, overflow);
            isoDate = result.Date;
            time = result.Time;
        }
        else
        {
            if (item.Cell is not JsString str)
                return ThrowHelper.ThrowTypeError<JsZonedDateTime>("The value cannot be converted to a Temporal.ZonedDateTime");

            var result = ParseIsoDateTime(str, [TemporalParseGoal.ZonedDateTime]);
            timeZone = ToTemporalTimeZoneIdentifier(JsValue.FromString(result.TimeZone.TimeZoneAnnotation!));
            offsetString = result.TimeZone.OffsetString;
            hasUtcDesignator = result.TimeZone.Z;
            calendar = CanonicalizeCalendar(result.Calendar ?? IsoCalendar);
            matchBehaviour = MatchBehaviour.MatchMinutes;
            if (offsetString is not null && result.OffsetHasSubMinutePrecision)
            {
                matchBehaviour = MatchBehaviour.MatchExactly;
            }

            var resolvedOptions = GetOptionsObject(options);
            disambiguation = GetTemporalDisambiguationOption(resolvedOptions);
            offsetOption = GetTemporalOffsetOption(resolvedOptions, TemporalOffsetOption.Reject);
            GetTemporalOverflowOption(resolvedOptions);
            isoDate = new IsoDate(result.Year!.Value, result.Month, result.Day);
            time = result.Time;
            hasTime = result.HasTime;
        }

        OffsetBehaviour offsetBehaviour;
        if (hasUtcDesignator)
        {
            offsetBehaviour = OffsetBehaviour.Exact;
        }
        else if (offsetString is null)
        {
            offsetBehaviour = OffsetBehaviour.Wall;
        }
        else
        {
            offsetBehaviour = OffsetBehaviour.Option;
        }

        long offsetNanoseconds = 0;
        if (offsetBehaviour == OffsetBehaviour.Option)
        {
            offsetNanoseconds = ParseDateTimeUtcOffset(offsetString!);
        }

        var epochNanoseconds = InterpretIsoDateTimeOffset(isoDate, hasTime ? time : null, offsetBehaviour, offsetNanoseconds, timeZone, disambiguation, offsetOption, matchBehaviour);
        return CreateTemporalZonedDateTime(epochNanoseconds, timeZone, calendar);
    }

    /// <summary>GetTemporalRelativeToOption(options)</summary>
    public static RelativeToRecord GetTemporalRelativeToOption(JsObject options)
    {
        var value = options.Get("relativeTo");
        if (value.IsUndefined)
            return default;

        var offsetBehaviour = OffsetBehaviour.Option;
        var matchBehaviour = MatchBehaviour.MatchExactly;
        string calendar;
        TemporalTimeZone? timeZone;
        string? offsetString;
        IsoDate isoDate;
        TimeRecord? time;
        if (value.Cell is JsObject obj)
        {
            switch (obj)
            {
                case JsZonedDateTime zonedDateTime:
                    return new RelativeToRecord(null, zonedDateTime);
                case JsPlainDate plainDate:
                    return new RelativeToRecord(plainDate, null);
                case JsPlainDateTime plainDateTime:
                    return new RelativeToRecord(CreateTemporalDate(plainDateTime.IsoDateTime.Date, plainDateTime.Calendar), null);
            }

            calendar = GetTemporalCalendarIdentifierWithIsoDefault(obj);
            var fields = PrepareCalendarFields(calendar, obj, CalendarFieldNames.YearMonthDay | CalendarFieldNames.Time | CalendarFieldNames.Offset | CalendarFieldNames.TimeZone, CalendarFieldNames.None, partial: false);
            var result = InterpretTemporalDateTimeFields(calendar, fields, TemporalOverflow.Constrain);
            timeZone = fields.TimeZone;
            offsetString = fields.OffsetString;
            if (offsetString is null)
            {
                offsetBehaviour = OffsetBehaviour.Wall;
            }

            isoDate = result.Date;
            time = result.Time;
        }
        else
        {
            if (value.Cell is not JsString str)
                return ThrowHelper.ThrowTypeError<RelativeToRecord>("The relativeTo option must be a string or an object");

            var result = ParseIsoDateTime(str, [TemporalParseGoal.ZonedDateTime, TemporalParseGoal.DateTime]);
            offsetString = result.TimeZone.OffsetString;
            var annotation = result.TimeZone.TimeZoneAnnotation;
            if (annotation is null)
            {
                timeZone = null;
            }
            else
            {
                timeZone = ToTemporalTimeZoneIdentifier(JsValue.FromString(annotation));
                if (result.TimeZone.Z)
                {
                    offsetBehaviour = OffsetBehaviour.Exact;
                }
                else if (offsetString is null)
                {
                    offsetBehaviour = OffsetBehaviour.Wall;
                }

                matchBehaviour = MatchBehaviour.MatchMinutes;
                if (offsetString is not null && result.OffsetHasSubMinutePrecision)
                {
                    matchBehaviour = MatchBehaviour.MatchExactly;
                }
            }

            calendar = CanonicalizeCalendar(result.Calendar ?? IsoCalendar);
            isoDate = new IsoDate(result.Year!.Value, result.Month, result.Day);
            time = result.HasTime ? result.Time : null;
        }

        if (timeZone is null)
            return new RelativeToRecord(CreateTemporalDate(isoDate, calendar), null);

        long offsetNs = 0;
        if (offsetBehaviour == OffsetBehaviour.Option)
        {
            offsetNs = ParseDateTimeUtcOffset(offsetString!);
        }

        var epochNanoseconds = InterpretIsoDateTimeOffset(isoDate, time, offsetBehaviour, offsetNs, timeZone, TemporalDisambiguation.Compatible, TemporalOffsetOption.Reject, matchBehaviour);
        return new RelativeToRecord(null, CreateTemporalZonedDateTime(epochNanoseconds, timeZone, calendar));
    }
}
