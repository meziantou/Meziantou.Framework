using Meziantou.Framework.Email.Internals;

namespace Meziantou.Framework.Email.Calendar;

/// <summary>An event of an iCalendar object (<c>VEVENT</c>): a meeting, an appointment or an all-day event, with its recurrence.</summary>
public sealed class VEvent : CalendarComponent
{
    /// <summary>Creates an event.</summary>
    public VEvent()
        : base("VEVENT")
    {
    }

    /// <summary>Gets or sets the unique identifier (<c>UID</c>).</summary>
    public string? Uid
    {
        get => GetProperty("UID")?.Value;
        set => SetValue("UID", value);
    }

    /// <summary>Gets or sets the summary, the subject of the event (<c>SUMMARY</c>).</summary>
    public string? Summary
    {
        get => GetText("SUMMARY");
        set => SetText("SUMMARY", value);
    }

    /// <summary>Gets or sets the description (<c>DESCRIPTION</c>).</summary>
    public string? Description
    {
        get => GetText("DESCRIPTION");
        set => SetText("DESCRIPTION", value);
    }

    /// <summary>Gets or sets the location (<c>LOCATION</c>).</summary>
    public string? Location
    {
        get => GetText("LOCATION");
        set => SetText("LOCATION", value);
    }

    /// <summary>Gets or sets the start (<c>DTSTART</c>).</summary>
    public CalendarDateTime? Start
    {
        get => GetDateTime("DTSTART");
        set => SetDateTime("DTSTART", value);
    }

    /// <summary>Gets or sets the end (<c>DTEND</c>), exclusive: the day after the last day of an all-day event.</summary>
    public CalendarDateTime? End
    {
        get => GetDateTime("DTEND");
        set => SetDateTime("DTEND", value);
    }

    /// <summary>Gets or sets the duration (<c>DURATION</c>), which an event has instead of an end, or <see langword="null"/> when it has none or a malformed one.</summary>
    /// <remarks>The days and the weeks of a duration are nominal ([RFC 5545] 3.3.6): an event of one day (<c>P1D</c>) ends at the same local time, even when the offset of its time zone changes. The value has days of 24 hours, and 24 hours are written as one day.</remarks>
    /// <exception cref="ArgumentException">The value has a fraction of a second: the durations of iCalendar are integer numbers of seconds.</exception>
    public TimeSpan? Duration
    {
        get => CalendarDuration.Parse(GetProperty("DURATION")?.Value);
        set => SetValue("DURATION", value is { } duration ? CalendarDuration.Format(duration) : null);
    }

    /// <summary>Gets whether the event lasts whole days: its start is a date.</summary>
    public bool IsAllDay => Start?.IsDate ?? false;

    /// <summary>Gets or sets the recurrence rule (<c>RRULE</c>), or <see langword="null"/> when there is none or when it cannot be read. <see cref="GetOccurrences"/> returns the occurrences of the event: the ones of the rule do not include the start of the event when the rule does not give it.</summary>
    public RecurrenceRule? RecurrenceRule
    {
        get => RecurrenceRules.Read(this);
        set => SetValue("RRULE", value?.ToString());
    }

    /// <summary>Gets the dates of the occurrences the recurrence excludes (<c>EXDATE</c>).</summary>
    public IReadOnlyList<CalendarDateTime> ExceptionDates => GetDates("EXDATE");

    /// <summary>Gets the dates of the occurrences the recurrence adds (<c>RDATE</c>). A period (<c>VALUE=PERIOD</c>) gives its start: its end or its duration, which replaces the one of the event for this occurrence, is only in the property.</summary>
    public IReadOnlyList<CalendarDateTime> RecurrenceDates => GetDates("RDATE");

    /// <summary>Gets or sets the original start of the occurrence this event replaces (<c>RECURRENCE-ID</c>), for an exception of a recurring event.</summary>
    public CalendarDateTime? RecurrenceId
    {
        get => GetDateTime("RECURRENCE-ID");
        set => SetDateTime("RECURRENCE-ID", value);
    }

    /// <summary>Gets or sets the organizer (<c>ORGANIZER</c>).</summary>
    public CalendarAttendee? Organizer
    {
        get => GetProperty("ORGANIZER") is { } property ? CalendarAttendee.FromLine(property) : null;
        set
        {
            RemoveProperties("ORGANIZER");
            if (value is not null)
            {
                Properties.Add(value.ToLine("ORGANIZER"));
            }
        }
    }

    /// <summary>Gets the attendees (<c>ATTENDEE</c>).</summary>
    public IReadOnlyList<CalendarAttendee> Attendees => [.. GetProperties("ATTENDEE").Select(CalendarAttendee.FromLine)];

    /// <summary>Gets or sets the status (<c>STATUS</c>): <c>TENTATIVE</c>, <c>CONFIRMED</c> or <c>CANCELLED</c>.</summary>
    public string? Status
    {
        get => GetProperty("STATUS")?.Value;
        set => SetValue("STATUS", value);
    }

    /// <summary>Gets or sets whether the event blocks time (<c>TRANSP</c>: <c>OPAQUE</c> or <c>TRANSPARENT</c>).</summary>
    public string? Transparency
    {
        get => GetProperty("TRANSP")?.Value;
        set => SetValue("TRANSP", value);
    }

    /// <summary>Gets the categories (<c>CATEGORIES</c>).</summary>
    public IReadOnlyList<string> Categories => [.. GetProperties("CATEGORIES").SelectMany(property => property.GetValues())];

    /// <summary>Gets or sets the revision of the event (<c>SEQUENCE</c>).</summary>
    public int? Sequence
    {
        get => GetInteger("SEQUENCE");
        set => SetInteger("SEQUENCE", value);
    }

    /// <summary>Gets or sets when the event was last modified (<c>LAST-MODIFIED</c>).</summary>
    public CalendarDateTime? LastModified
    {
        get => GetDateTime("LAST-MODIFIED");
        set => SetDateTime("LAST-MODIFIED", value);
    }

    /// <summary>Gets or sets when the object was written (<c>DTSTAMP</c>).</summary>
    public CalendarDateTime? Stamp
    {
        get => GetDateTime("DTSTAMP");
        set => SetDateTime("DTSTAMP", value);
    }

    /// <summary>Creates the builder of an appointment of Outlook from the event: its times in UTC (with the time zones of the calendar), its recurrence and the time zone of its start when Outlook can represent the rule, its attendees and its first reminder.</summary>
    /// <remarks>The events of the calendar with the same <c>UID</c> and a <c>RECURRENCE-ID</c> are the modified occurrences of the recurrence, or its deleted ones when their status is <c>CANCELLED</c>. The additional dates (<c>RDATE</c>) are not converted, as Outlook cannot represent them. The reminder is relative to the start: an alarm at a given time (<c>TRIGGER;VALUE=DATE-TIME</c>) gives the time between this alarm and the start, which applies to each occurrence of a series.</remarks>
    /// <returns>The builder.</returns>
    /// <exception cref="NotSupportedException">The definition of a time zone has a recurrence rule that is not supported, as <see cref="VTimeZone.GetUtcOffset"/> describes.</exception>
    public MapiAppointmentBuilder ToMapiAppointmentBuilder() => Internals.CalendarConverter.ToAppointment(this);

    /// <summary>Adds an attendee.</summary>
    /// <param name="attendee">The attendee.</param>
    public void AddAttendee(CalendarAttendee attendee)
    {
        ArgumentNullException.ThrowIfNull(attendee);
        Properties.Add(attendee.ToLine("ATTENDEE"));
    }

    /// <summary>Sets the categories: they replace the ones of all the <c>CATEGORIES</c> properties.</summary>
    /// <param name="categories">The categories.</param>
    public void SetCategories(IEnumerable<string> categories)
    {
        ArgumentNullException.ThrowIfNull(categories);
        var list = categories.ToList();
        RemoveProperties("CATEGORIES");
        if (list.Count > 0)
        {
            SetValue("CATEGORIES", string.Join(",", list.Select(ContentLine.EncodeText)));
        }
    }

    /// <summary>Adds a date to the dates the recurrence excludes (<c>EXDATE</c>).</summary>
    /// <param name="date">The original start of the occurrence.</param>
    public void AddExceptionDate(CalendarDateTime date)
    {
        var line = new ContentLine("EXDATE", "");
        date.Apply(line);
        Properties.Add(line);
    }

    /// <summary>Returns the start times of the occurrences of the event: its start, the dates of its recurrence rule and <c>RDATE</c>, without the dates of <c>EXDATE</c>. The times are in the basis of the start (UTC, local in its time zone, or floating): the dates in another time zone are converted to the time zone of the start, and keep their local time when one of the two is floating or when the calendar does not define its time zone. The end of the rule in UTC (<c>UNTIL</c>) is compared with the times of the occurrences in UTC.</summary>
    /// <returns>The start times, in order; infinitely many for a rule without an end.</returns>
    /// <exception cref="NotSupportedException">The recurrence rule repeats the event, but cannot be evaluated (<c>RSCALE=CHINESE</c>, <c>BYMONTHDAY</c> in a weekly rule, or a frequency of less than a day for an event whose start is a date), or the definition of a time zone has such a rule, as <see cref="VTimeZone.GetUtcOffset"/> describes.</exception>
    public IEnumerable<DateTime> GetOccurrences()
    {
        if (Start is not { } start)
        {
            return [];
        }

        var excluded = GetExcludedOccurrences().ToHashSet();
        var timeZone = FindTimeZone(start);
        var additional = RecurrenceDates.Select(date => ToStartBasis(date, start, timeZone)).Order().ToList();
        return Merge(GetRuleOccurrences(start), additional).Where(date => !excluded.Contains(date));
    }

    /// <summary>Returns the start of the event and the occurrences of its rule, without <c>RDATE</c> and <c>EXDATE</c>.</summary>
    internal IEnumerable<DateTime> GetRuleOccurrences(CalendarDateTime start)
    {
        if (GetProperty("RRULE") is not { } property)
        {
            return [start.Value];
        }

        if (RecurrenceRules.Parse(property.Value) is not { } rule)
        {
            return RecurrenceRules.IsUnsupported(property.Value) ? throw new NotSupportedException($"The recurrence rule '{property.Value}' is not supported.") : [start.Value];
        }

        if (start.IsDate)
        {
            RemoveTimes(rule);
        }

        if (rule.EndDate is not { Kind: DateTimeKind.Utc } until || start.IsUtc || start.IsDate)
        {
            return RecurrenceRules.GetOccurrences(rule, start.Value);
        }

        if (FindTimeZone(start) is not { } timeZone || timeZone.GetUtcOffset(start.Value) is null)
        {
            rule.EndDate = DateTime.SpecifyKind(until, DateTimeKind.Unspecified);
            return RecurrenceRules.GetOccurrences(rule, start.Value);
        }

        // The local times are not in the order of the times in UTC around a transition: the occurrences are compared in UTC.
        // An offset is less than a day: it is needed only for the occurrences less than a day from the end.
        var untilTicks = until.Ticks;
        rule.EndDate = new DateTime(Math.Min(untilTicks + TimeSpan.TicksPerDay, DateTime.MaxValue.Ticks), DateTimeKind.Unspecified);
        return RecurrenceRules.GetOccurrences(rule, start.Value).Where((date, index) =>
            index == 0 ||
            date.Ticks <= untilTicks - TimeSpan.TicksPerDay ||
            (timeZone.GetUtcOffset(date) is { } offset && date.Ticks - offset.Ticks <= untilTicks));
    }

    /// <summary>Removes the times of the rule of an event whose start is a date: <c>BYHOUR</c>, <c>BYMINUTE</c> and <c>BYSECOND</c> are ignored ([RFC 5545] 3.3.10).</summary>
    /// <exception cref="NotSupportedException">The rule gives several times a day.</exception>
    private static void RemoveTimes(RecurrenceRule rule)
    {
        var hasTimes = rule.ByHours is not null || rule.ByMinutes is not null || rule.BySeconds is not null;
        if (rule is HourlyRecurrenceRule or MinutelyRecurrenceRule or SecondlyRecurrenceRule || (hasTimes && rule.BySetPositions is not null))
        {
            throw new NotSupportedException($"The recurrence rule '{rule}' is not supported for an event whose start is a date.");
        }

        rule.ByHours = null;
        rule.ByMinutes = null;
        rule.BySeconds = null;
    }

    /// <summary>Returns the dates of <c>EXDATE</c>, in the basis of the start.</summary>
    internal IEnumerable<DateTime> GetExcludedOccurrences()
    {
        if (Start is not { } start)
        {
            yield break;
        }

        var timeZone = FindTimeZone(start);
        foreach (var occurrence in ExceptionDates.SelectMany(date => GetOccurrenceStarts(date, start, timeZone)))
        {
            yield return occurrence;
        }
    }

    /// <summary>Returns the starts of the occurrences a date of <c>EXDATE</c> or <c>RECURRENCE-ID</c> can denote, in the basis of the start: two when a transition repeats the local time.</summary>
    /// <param name="date">The date.</param>
    /// <param name="start">The start of the event.</param>
    /// <param name="timeZone">The time zone of <paramref name="start"/>, or <see langword="null"/>.</param>
    internal IEnumerable<DateTime> GetOccurrenceStarts(CalendarDateTime date, CalendarDateTime start, VTimeZone? timeZone)
    {
        if (timeZone is null || !TryGetInstant(date, start, timeZone, out var utc, out var offsets))
        {
            yield return ToStartBasis(date, start, timeZone);
            yield break;
        }

        // The local times that denote the same time, with the offset after the transition, or before it for a local time the transition skips
        var local = AddOffset(utc, offsets.Offset);
        if (timeZone.GetUtcOffset(local) == offsets.Offset)
        {
            yield return local;
        }

        if (offsets.PreviousOffset != offsets.Offset)
        {
            local = AddOffset(utc, offsets.PreviousOffset);
            if (timeZone.GetUtcOffset(local) == offsets.PreviousOffset)
            {
                yield return local;
            }
        }
    }


    private static IEnumerable<DateTime> Merge(IEnumerable<DateTime> occurrences, List<DateTime> additional)
    {
        var index = 0;
        DateTime? previous = null;
        foreach (var occurrence in occurrences)
        {
            while (index < additional.Count && additional[index] < occurrence)
            {
                if (additional[index] != previous)
                {
                    yield return additional[index];
                    previous = additional[index];
                }

                index++;
            }

            if (occurrence != previous)
            {
                yield return occurrence;
                previous = occurrence;
            }
        }

        for (; index < additional.Count; index++)
        {
            if (additional[index] != previous)
            {
                yield return additional[index];
                previous = additional[index];
            }
        }
    }

    /// <summary>Converts a date of EXDATE or RDATE to the basis of the start: a date gets the time of the start, a time in UTC or in another time zone is converted to the time zone of the start.</summary>
    private DateTime ToStartBasis(CalendarDateTime date, CalendarDateTime start, VTimeZone? timeZone)
    {
        if (start.IsDate || date.IsDate)
        {
            return DateTime.SpecifyKind(date.Value.Date + (start.IsDate ? TimeSpan.Zero : start.Value.TimeOfDay), start.Value.Kind);
        }

        if (timeZone is not null && TryGetInstant(date, start, timeZone, out var instant, out var offsets))
        {
            return AddOffset(instant, offsets.Offset);
        }

        if (!date.IsUtc && start.IsUtc && date.ToUtc(Calendar) is { } utc)
        {
            return utc;
        }

        return DateTime.SpecifyKind(date.Value, start.Value.Kind);
    }

    /// <summary>Gets the time in UTC of a date of EXDATE or RDATE to convert to the time zone of the start, and the offsets of the time zone of the start at this time.</summary>
    private bool TryGetInstant(CalendarDateTime date, CalendarDateTime start, VTimeZone timeZone, out DateTime utc, out (TimeSpan Offset, TimeSpan PreviousOffset) offsets)
    {
        utc = default;
        offsets = default;
        if (start.IsDate || date.IsDate || start.IsUtc || string.Equals(date.TimeZoneId, start.TimeZoneId, StringComparison.Ordinal))
        {
            return false;
        }

        if (date.ToUtc(Calendar) is not { } value || timeZone.GetOffsetsAtUtc(value) is not { } values)
        {
            return false;
        }

        utc = value;
        offsets = values;
        return true;
    }

    internal VTimeZone? FindTimeZone(CalendarDateTime date) => date.TimeZoneId is { } id ? Calendar?.FindTimeZone(id) : null;

    private static DateTime AddOffset(DateTime utc, TimeSpan offset) => new(Math.Clamp(utc.Ticks + offset.Ticks, DateTime.MinValue.Ticks, DateTime.MaxValue.Ticks), DateTimeKind.Unspecified);

    private List<CalendarDateTime> GetDates(string name)
    {
        var result = new List<CalendarDateTime>();
        foreach (var property in GetProperties(name))
        {
            var timeZone = property.GetParameter("TZID");
            foreach (var value in property.Value.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                // A period of RDATE: a start, then an end or a duration ([RFC 5545] 3.3.9)
                var separator = name == "RDATE" ? value.IndexOf('/', StringComparison.Ordinal) : -1;
                if (CalendarDateTime.Parse(separator < 0 ? value : value[..separator], timeZone) is { } date)
                {
                    result.Add(date);
                }
            }
        }

        return result;
    }
}
