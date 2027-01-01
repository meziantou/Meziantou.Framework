using System.Buffers.Binary;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Email.Internals;

namespace Meziantou.Framework.Email.Fuzz;

/// <summary>
/// The vCard and iCalendar readers read any text. A card written in any version reads back with the same values; a calendar
/// written and read back writes the same text. The occurrences of a recurrence rule are in order, after the start, and as
/// many as <c>COUNT</c>; a rule written and read back writes the same text.
/// The offsets of a time zone are the ones of its observances, the occurrences of the rule of an event are not after its end in
/// UTC, and a duration written and read back is the same.
/// The recurrence of Outlook made from an event has its dates in order, and has the same occurrences as the event. The day of a
/// task is the one of its to-do. The occurrences of the event made from an Outlook appointment are on the days of its pattern, and
/// a malformed item throws only the documented exception.
/// </summary>
public static partial class EmailFuzzTargets
{
    private const string CalendarSeedPrefix = "TestData/Calendar/";

    private static readonly string[] CalendarTokens =
    [
        "BEGIN:VCARD\r\n", "END:VCARD\r\n", "VERSION:2.1\r\n", "VERSION:3.0\r\n", "VERSION:4.0\r\n", "FN:", "N:", "EMAIL;TYPE=work:", "TEL;CELL:", "ADR;HOME:", "ORG:", "BDAY:", "PHOTO;ENCODING=b;TYPE=PNG:", "data:image/png;base64,",
        ";CHARSET=UTF-8;ENCODING=QUOTED-PRINTABLE:", "=C3=A9", "=\r\n", "=0D=0A", "item1.", ";PREF=2", ";VALUE=uri", ";LABEL=\"", ";LANGUAGE=en", "TITLE:", "ROLE:", "NOTE:", "KEY;ENCODING=BASE64:",
        "BEGIN:VCALENDAR\r\n", "END:VCALENDAR\r\n", "BEGIN:VEVENT\r\n", "END:VEVENT\r\n", "BEGIN:VTIMEZONE\r\n", "BEGIN:STANDARD\r\n", "BEGIN:DAYLIGHT\r\n", "TZOFFSETTO:+0100\r\n",
        "DTSTART;TZID=Europe/Paris:", "DTSTART;VALUE=DATE:", "20260115T090000Z", "RRULE:FREQ=", "WEEKLY", "MONTHLY", "YEARLY", ";BYDAY=", "-1FR", "2MO", "1MO,1TU", ";BYMONTHDAY=", ";BYSETPOS=", ";COUNT=", ";UNTIL=", ";INTERVAL=", "EXDATE:", "RDATE:", "DURATION:PT1H", "DURATION:P1D", "DURATION:P1W", "RDATE;VALUE=PERIOD:", "20260115T090000Z/PT1H", "RECURRENCE-ID:", "UID:", "STATUS:CANCELLED\r\n", "RSCALE=GREGORIAN;", ";SKIP=FORWARD",
        "BEGIN:VALARM\r\n", "END:VALARM\r\n", "TRIGGER;RELATED=END:-PT15M", "TRIGGER;VALUE=DATE-TIME:", "BEGIN:VTODO\r\n", "END:VTODO\r\n", "DUE;TZID=Europe/Paris:",
        "\\n", "\\,", "\\;", "\r\n ", ":", ";", ",", "\"",
    ];

    private static IEnumerable<(string Name, byte[] Data)> GetCalendarVcfSeeds() => GetCalendarSeeds(".vcf").Concat(GetCardSeeds());

    private static IEnumerable<(string Name, byte[] Data)> GetICalendarReadSeeds() => GetCalendarSeeds(".ics").Concat(GetTimeZoneSeeds()).Concat(GetEventSeeds());

    [FuzzTarget("vcard-read")]
    [FuzzSeedSource(nameof(GetCalendarVcfSeeds))]
    [FuzzDictionary(nameof(CalendarTokens))]
    internal static void VCardRead(ReadOnlySpan<byte> data)
    {
        var cards = VCard.Load(data);
        if (cards is [var single])
        {
            CheckLists(Internals.ContentLineReader.DecodeFile(data), single);
        }

        foreach (var card in cards)
        {
            var hasFormattedName = card.FormattedName is not null;
            foreach (var version in Enum.GetValues<VCardVersion>())
            {
                var written = card.ToString(version);
                var copies = VCard.Parse(written);
                FuzzAssert.Equal(1, copies.Count, "A card written in " + version + " reads as " + copies.Count + " cards");

                // The URIs of the telephones are numbers in vCard 2.1 and 3.0, unless the card was read in this version
                var expected = DescribeCard(card, hasFormattedName, hasTelephoneNumbers: version != VCardVersion.V40 && version != card.Version);
                FuzzAssert.Equal(expected, DescribeCard(copies[0], hasFormattedName), "A card written in " + version + " reads back differently");

                FuzzAssert.Equal(DescribeProperties(written), DescribeProperties(copies[0].ToString(version)), "A card written in " + version + " and read back writes different properties");
                CheckUris(written, card);
                CheckTypes(written, card, version);
                CheckPreferences(written, version);
            }
        }
    }

    [FuzzTarget("ical-read")]
    [FuzzSeedSource(nameof(GetICalendarReadSeeds))]
    [FuzzDictionary(nameof(CalendarTokens))]
    internal static void ICalendarRead(ReadOnlySpan<byte> data)
    {
        IReadOnlyList<VCalendar> calendars;
        try
        {
            calendars = VCalendar.Load(data);
        }
        catch (InvalidEmailDataException)
        {
            return;
        }

        foreach (var calendar in calendars)
        {
            var written = calendar.ToString();
            var copy = VCalendar.Parse(written);
            FuzzAssert.Equal(1, copy.Count, "A calendar written reads as " + copy.Count + " calendars");
            FuzzAssert.Equal(written, copy[0].ToString(), "A calendar written and read back writes a different text");
            foreach (var ev in calendar.Events)
            {
                CheckOccurrences(ev.GetOccurrences, ev.Start?.Value);
                try
                {
                    CheckTimes(calendar, ev);
                    var appointment = ev.ToMapiAppointmentBuilder();
                    FuzzAssert.True(appointment.Reminder is null || appointment.Reminder >= TimeSpan.Zero, "The reminder is after the start");
                    CheckNominalDuration(ev, appointment);
                    CheckRecurrence(ev, appointment);
                }
                catch (NotSupportedException)
                {
                }
            }

            CheckSharedOccurrences(written);
            foreach (var todo in calendar.Todos)
            {
                try
                {
                    var task = todo.ToMapiTaskBuilder();
                    FuzzAssert.Equal(todo.Start?.Value.Date, task.StartDate, "The task does not start on the day of the to-do");
                    FuzzAssert.Equal(todo.Due?.Value.Date, task.DueDate, "The task is not due on the day of the to-do");
                }
                catch (NotSupportedException)
                {
                }
            }

            CheckMeetingMessage(calendar);
        }
    }

    /// <summary>The events that have the same modified occurrences give the same recurrences as when each of them is converted alone.</summary>
    private static void CheckSharedOccurrences(string text)
    {
        var events = VCalendar.Parse(text)[0].Events.Take(9).ToList();
        if (events.Count is < 2 or > 8 || !events.Exists(ev => ev.RecurrenceId is not null))
        {
            return;
        }

        for (var i = 0; i < events.Count; i++)
        {
            string shared;
            try
            {
                shared = Describe(events[i]);
            }
            catch (NotSupportedException)
            {
                continue;
            }

            FuzzAssert.Equal(Describe(VCalendar.Parse(text)[0].Events.ElementAt(i)), shared, "An event converted after the other ones has another recurrence");
        }

        static string Describe(VEvent ev) => ev.ToMapiAppointmentBuilder().Recurrence is not { } recurrence ? "" :
            string.Join(',', recurrence.DeletedInstanceDates.Select(date => date.Ticks)) + "|" + string.Join(',', recurrence.Exceptions.Select(exception => exception.OriginalStartDate.Ticks + " " + exception.StartDateTime.Ticks + " " + exception.EndDateTime.Ticks + " " + exception.Subject));
    }

    /// <summary>An event that lasts days, and that starts in a time zone, ends at the same local time.</summary>
    private static void CheckNominalDuration(VEvent ev, MapiAppointmentBuilder builder)
    {
        if (ev.End is not null || ev.Start is not { IsDate: false, IsUtc: false } start || start.ToUtc(ev.Calendar) is null
            || ev.GetProperty("DURATION")?.Value.Trim().ToUpperInvariant() is not [.., 'D' or 'W'] || ev.Duration is not { } duration
            || start.Value.Year + (duration.TotalDays / 365) is < 3 or > 9900)
        {
            return;
        }

        FuzzAssert.Equal(new CalendarDateTime(start.Value + duration, start.TimeZoneId).ToUtc(ev.Calendar), builder.End, "An event that lasts days does not end at the same local time");
    }

    /// <summary>The dates of a recurrence of Outlook are in order, and the appointment has the same occurrences as its event.</summary>
    private static void CheckRecurrence(VEvent ev, MapiAppointmentBuilder builder)
    {
        if (builder.Recurrence is not { } recurrence || ev.Start is not { } start)
        {
            return;
        }

        FuzzAssert.True(recurrence.EndDate >= recurrence.StartDate, "The recurrence ends before its start");
        FuzzAssert.True(recurrence.Period > 0 && recurrence.FirstDateTime >= 0, "The recurrence has an invalid period");
        CheckDates(recurrence.DeletedInstanceDates);
        CheckDates(recurrence.ModifiedInstanceDates, allowDuplicates: true);
        FuzzAssert.Equal(recurrence.ModifiedInstanceDates.Count, recurrence.Exceptions.Count, "The number of modified dates is not the number of exceptions");
        FuzzAssert.True(recurrence.Exceptions.All(exception => recurrence.DeletedInstanceDates.Contains(exception.OriginalStartDate.Date)), "The original date of an exception is not deleted");

        // The day 31 of the pattern is the last day of the shorter months, which the rule skips; the modified occurrences can be cancelled
        if (recurrence is { PatternType: MapiRecurrencePatternType.Month, DayOfMonth: >= 31 } || ev.RecurrenceDates.Count > 0 || start.Value.Year > 4000 || ev.Calendar!.Events.Any(other => other.RecurrenceId is not null))
        {
            return;
        }

        // Outlook has the offsets of a time zone in minutes: the start is the same in UTC, but not in the local time
        var occurrences = ev.GetOccurrences().Take(20).ToList();
        if (ev.FindTimeZone(start) is { } timeZone && occurrences.Prepend(start.Value).Any(occurrence => timeZone.GetUtcOffset(occurrence) is { } offset && offset.Ticks % TimeSpan.TicksPerMinute != 0))
        {
            return;
        }

        var appointment = (MapiAppointment)MsgFile.Load(MsgFile.ToByteArray(builder));
        var copy = new VCalendar().AddAppointment(appointment);
        FuzzAssert.True(occurrences.SequenceEqual(copy.GetOccurrences().Take(20)), "The appointment does not have the occurrences of its event");
    }

    private static void CheckDates(IEnumerable<DateTime> dates, bool allowDuplicates = false)
    {
        DateTime? previous = null;
        foreach (var date in dates)
        {
            FuzzAssert.True(previous is null || date > previous || (allowDuplicates && date == previous), "The dates of the recurrence are not in order");
            previous = date;
        }
    }

    /// <summary>Converts an item of Outlook to a calendar or a card: a malformed item throws only an <see cref="EmailException"/>, and does not modify the calendar.</summary>
    private static void ConvertItem(MapiMessage item)
    {
        var calendar = new VCalendar();
        try
        {
            switch (item)
            {
                case MapiAppointment appointment:
                    CheckOccurrences(calendar.AddAppointment(appointment).GetOccurrences, start: null);
                    break;
                case MapiTask task:
                    calendar.AddTask(task);
                    break;
                case MapiContact contact:
                    _ = VCard.Parse(VCard.FromMapi(contact).ToString());
                    return;
                default:
                    return;
            }
        }
        catch (EmailException)
        {
            FuzzAssert.Equal(0, calendar.Components.Count, "The calendar is modified by an item that is not converted");
            return;
        }

        var written = calendar.ToString();
        FuzzAssert.Equal(written, VCalendar.Parse(written).Single().ToString(), "The calendar of an item reads back differently");
    }

    /// <summary>The occurrences of the event of an appointment are on the days of its pattern, in the time zone of the appointment.</summary>
    private static void ConvertRecurrence(MapiRecurrencePattern pattern)
    {
        if (pattern.StartDate.Year is < 1602 or > 4000 || pattern.StartTimeOffset < TimeSpan.Zero)
        {
            return;
        }

        var localStart = pattern.StartDate.Date + pattern.StartTimeOffset;
        foreach (var offset in new[] { -8, 0, 13 })
        {
            var start = DateTime.SpecifyKind(localStart.AddHours(-offset), DateTimeKind.Utc);
            var builder = new MapiAppointmentBuilder { Start = start, End = start.AddHours(1), Recurrence = pattern };
            var appointment = (MapiAppointment)MsgFile.Load(MsgFile.ToByteArray(builder));
            ConvertItem(appointment);

            var calendar = new VCalendar();
            VEvent ev;
            try
            {
                ev = calendar.AddAppointment(appointment);
            }
            catch (EmailException)
            {
                continue;
            }

            FuzzAssert.Equal(localStart, ev.Start?.Value, "The event does not start at the local time of the appointment");
            FuzzAssert.Equal(start, ev.Start?.ToUtc(calendar), "The event does not start at the time of the appointment");
            if (ev.RecurrenceRule is null)
            {
                continue;
            }

            // The start is always an occurrence
            foreach (var occurrence in ev.GetOccurrences().Where(occurrence => occurrence != localStart).Take(20))
            {
                var isInPattern = pattern.PatternType switch
                {
                    MapiRecurrencePatternType.Week or MapiRecurrencePatternType.MonthNth => ((int)pattern.DaysOfWeek & 0x7F) == 0 || ((int)pattern.DaysOfWeek & (1 << (int)occurrence.DayOfWeek)) != 0,
                    MapiRecurrencePatternType.Month when pattern.DayOfMonth is > 0 and < 31 => occurrence.Day == pattern.DayOfMonth,
                    MapiRecurrencePatternType.Month when pattern.DayOfMonth >= 31 => occurrence.Day == DateTime.DaysInMonth(occurrence.Year, occurrence.Month),
                    MapiRecurrencePatternType.MonthEnd => occurrence.Day == DateTime.DaysInMonth(occurrence.Year, occurrence.Month),
                    _ => true,
                };
                FuzzAssert.True(isInPattern, "An occurrence is not on a day of the pattern");
                FuzzAssert.Equal(localStart.TimeOfDay, occurrence.TimeOfDay, "An occurrence is not at the time of the pattern");
            }
        }
    }

    /// <summary>The offset of a local time is one of the offsets of its time zone, and the occurrences of a rule are not after its end in UTC.</summary>
    private static void CheckTimes(VCalendar calendar, VEvent ev)
    {
        if (ev.Start is not { IsDate: false, IsUtc: false, TimeZoneId: { } id } start || start.ToUtc(calendar) is not { } utc || calendar.FindTimeZone(id) is not { } timeZone)
        {
            return;
        }

        var offsets = timeZone.Components.SelectMany(component => new[] { component.GetProperty("TZOFFSETFROM"), component.GetProperty("TZOFFSETTO") }).Select(property => VTimeZone.ParseOffset(property?.Value)).ToHashSet();
        FuzzAssert.True(offsets.Contains(start.Value - utc), "The offset is not one of the offsets of the time zone");
        FuzzAssert.True(offsets.Contains(timeZone.GetOffsetsAtUtc(utc)?.Offset), "The offset of the time in UTC is not one of the offsets of the time zone");

        // The start is the first occurrence, even when it is after the end
        if (ev.RecurrenceRule?.EndDate is { Kind: DateTimeKind.Utc } until)
        {
            foreach (var occurrence in ev.GetRuleOccurrences(start).Skip(1).Take(20))
            {
                FuzzAssert.True(new CalendarDateTime(occurrence, id).ToUtc(calendar) is not { } occurrenceUtc || occurrenceUtc <= until, "An occurrence is after the end of the rule");
            }
        }
    }

    /// <summary>A duration written and read back is the same, and a duration with a fraction of a second is rejected.</summary>
    [FuzzTarget("ical-duration")]
    [FuzzSeedSource(nameof(GetDurationSeeds))]
    [FuzzDictionary(nameof(CalendarTokens))]
    internal static void DurationRead(ReadOnlySpan<byte> data)
    {
        var text = FuzzText.Decode(data);
        var duration = CalendarDuration.Parse(text);
        FuzzAssert.Equal(GetDurationSeconds(text) * TimeSpan.TicksPerSecond, duration?.Ticks, "A duration is not the sum of its units");
        if (duration is { } parsed)
        {
            FuzzAssert.Equal(parsed, CalendarDuration.Parse(CalendarDuration.Format(parsed)), "A duration written and read back is different");
        }

        if (data.Length >= sizeof(long))
        {
            var value = TimeSpan.FromTicks(BinaryPrimitives.ReadInt64LittleEndian(data));
            string written;
            try
            {
                written = CalendarDuration.Format(value);
            }
            catch (ArgumentException)
            {
                FuzzAssert.True(value.Ticks % TimeSpan.TicksPerSecond != 0, "A duration in seconds is rejected");
                return;
            }

            FuzzAssert.Equal(value, CalendarDuration.Parse(written), "A duration written and read back is different");
        }
    }

    /// <summary>Returns the number of seconds of a duration, or <see langword="null"/> when its text does not match the grammar (where a unit can be skipped) or is out of the range of <see cref="TimeSpan"/>.</summary>
    private static long? GetDurationSeconds(string text)
    {
        if (DurationRegex().Match(text.Trim()) is not { Success: true } match)
        {
            return null;
        }

        Int128 result = 0;
        foreach (var (name, factor) in new[] { ("w", 7 * 86400), ("d", 86400), ("h", 3600), ("m", 60), ("s", 1) })
        {
            // A number of more digits is larger than any duration
            var digits = match.Groups[name].Value.TrimStart('0');
            result += digits.Length > 20 ? Int128.MaxValue / 1000 : digits.Length == 0 ? 0 : Int128.Parse(digits, System.Globalization.CultureInfo.InvariantCulture) * factor;
        }

        return result > TimeSpan.MaxValue.Ticks / TimeSpan.TicksPerSecond ? null : (long)result * (match.Value[0] == '-' ? -1 : 1);
    }

    [System.Text.RegularExpressions.GeneratedRegex("""\A[+-]?[Pp](?:(?<w>[0-9]+)[Ww]|(?=[0-9Tt])(?:(?<d>[0-9]+)[Dd])?(?:[Tt](?=[0-9])(?:(?<h>[0-9]+)[Hh])?(?:(?<m>[0-9]+)[Mm])?(?:(?<s>[0-9]+)[Ss])?)?)\z""", System.Text.RegularExpressions.RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: -1)]
    private static partial System.Text.RegularExpressions.Regex DurationRegex();

    private static IEnumerable<(string Name, byte[] Data)> GetDurationSeeds()
    {
        string[] durations = ["P1W", "PT1H30M", "-P1D", "PT0S", "PT1S", "-PT1S", "-P1DT1H1M1S", "P", "PT0.5S", "P2635249153387078803W", "PT", "P1DT", "P1W1D", "P1WT1H", "PT2M1H", "PT1H1H", "P1H", "PT1D", "PT1H30S", "+p1dt2h3m4s", "P10675199DT2H48M5S", "P10675199DT2H48M6S"];
        for (var i = 0; i < durations.Length; i++)
        {
            yield return FuzzSeed.FromText("duration-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), durations[i]);
        }

        long[] ticks = [5_000_000, -5_000_000, 15_000_000, -15_000_000, 10_000_000, -10_000_000, 0, long.MinValue, long.MaxValue];
        for (var i = 0; i < ticks.Length; i++)
        {
            var data = new byte[sizeof(long)];
            BinaryPrimitives.WriteInt64LittleEndian(data, ticks[i]);
            yield return ("ticks-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), data);
        }
    }

    /// <summary>An invitation converts to a meeting message, which keeps its type and its UID in an .msg file, and converts back to an invitation with the same method and UID.</summary>
    private static void CheckMeetingMessage(VCalendar calendar)
    {
        MapiMeetingMessageBuilder? builder;
        try
        {
            builder = Internals.CalendarConverter.ToMeetingMessage(calendar);
        }
        catch (NotSupportedException)
        {
            return;
        }

        if (builder is null)
        {
            return;
        }

        var message = MsgFile.Load(MsgFile.ToByteArray(builder));
        var meeting = message as MapiMeetingMessage;
        FuzzAssert.True(meeting is not null, "The meeting message reads as a " + message.GetType().Name);
        FuzzAssert.Equal(builder.MeetingMessageType, meeting.MeetingMessageType, "The meeting message has a different type");
        FuzzAssert.Equal(builder.Uid, meeting.Uid, "The meeting message has a different UID");

        var back = new VCalendar();
        var ev = back.AddMeetingMessage(meeting);
        FuzzAssert.Equal(calendar.Method?.Trim().ToUpperInvariant(), back.Method, "The invitation has a different method");
        if (meeting.Uid is not null)
        {
            FuzzAssert.Equal(meeting.Uid, ev.Uid, "The invitation has a different UID");
        }

        var copy = Internals.CalendarConverter.ToMeetingMessage(VCalendar.Parse(back.ToString())[0]);
        FuzzAssert.Equal(builder.MeetingMessageType, copy?.MeetingMessageType, "The invitation converts back to a different meeting message");
    }

    /// <summary>A UID stored in a global object identifier reads back unchanged, except an encoded identifier, which reads back in uppercase without its instance date, and stays the same after that.</summary>
    [FuzzTarget("meeting-uid")]
    [FuzzSeedSource(nameof(GetMeetingUidSeeds))]
    internal static void MeetingUid(ReadOnlySpan<byte> data)
    {
        _ = Internals.GlobalObjectId.ToUid(data);
        var text = FuzzText.Decode(data);
        var uid = Internals.GlobalObjectId.ToUid(Internals.GlobalObjectId.FromUid(text));
        FuzzAssert.True(uid is not null, "The identifier of a UID is not an identifier");
        FuzzAssert.Equal(uid, Internals.GlobalObjectId.ToUid(Internals.GlobalObjectId.FromUid(uid)), "The UID of an identifier changes when it is stored again");
        var utf8 = Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(text));
        if (!text.StartsWith("040000008200E00074C5B7101A82E008", StringComparison.OrdinalIgnoreCase) && utf8 == text)
        {
            FuzzAssert.Equal(text, uid, "A UID that is not an encoded identifier changes");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetMeetingUidSeeds()
    {
        yield return FuzzSeed.FromText("third-party", "meeting-42@example.com");
        yield return FuzzSeed.FromText("encoded", "040000008200E00074C5B7101A82E00807EA0302C0E2F0E9B9D3D801000000000000000010000000C4A5E4E6E6AE4F4BA0E9D1A4B2A3C1F0");
        yield return FuzzSeed.FromText("short", "040000008200E00074C5B7101A82E008");
        yield return FuzzSeed.FromText("empty", "");
    }

    [FuzzTarget("ical-recurrence")]
    [FuzzSeedSource(nameof(GetRecurrenceRuleSeeds))]
    [FuzzDictionary(nameof(CalendarTokens))]
    internal static void RecurrenceRead(string text)
    {
        var newLine = text.IndexOf('\n', StringComparison.Ordinal);
        var start = new DateTime(2026, 1, 15, 9, 0, 0);
        if (newLine >= 0 && CalendarDateTime.Parse(text[..newLine]) is { } parsed)
        {
            start = parsed.Value;
        }

        var ruleText = newLine >= 0 ? text[(newLine + 1)..] : text;
        var ev = new VEvent { Start = new CalendarDateTime(start) };
        ev.SetValue("RRULE", ruleText);
        var rule = ev.RecurrenceRule;
        if (rule is null)
        {
            CheckOccurrences(ev.GetOccurrences, start, count: 1);
            return;
        }

        var written = rule.ToString();
        FuzzAssert.Equal(written, RecurrenceRules.Parse(written)?.ToString(), "A rule written and read back writes a different text");
        CheckOccurrences(ev.GetOccurrences, start, Math.Max(1, rule.Occurrences ?? int.MaxValue));

        // The rule that is set is the one that is read, and an invalid one is not set
        foreach (var changed in (RecurrenceRule[])[rule, rule with { Occurrences = 2 }, rule with { EndDate = start }, rule with { ByMonthDays = [1] }, rule with { BySetPositions = [1] }])
        {
            var todo = new VTodo();
            try
            {
                todo.RecurrenceRule = changed;
            }
            catch (ArgumentException)
            {
                FuzzAssert.True(todo.GetProperty("RRULE") is null, "An invalid rule is set");
                continue;
            }

            FuzzAssert.Equal(changed.Text, todo.RecurrenceRule?.Text, "The rule that is read is not the one that was set");
        }

        // The occurrences are the start, then the ones of the rule
        var maxCount = Math.Min(50, Math.Max(1, rule.Occurrences ?? int.MaxValue));
        var ruleOccurrences = rule.GetNextOccurrences(start).Take(maxCount).Where(occurrence => occurrence != start);
        FuzzAssert.True(ev.GetOccurrences().Take(maxCount).SequenceEqual(ruleOccurrences.Prepend(start).Take(maxCount)), "The occurrences are not the start and the occurrences of the rule");

        // A weekly rule that has only an interval repeats the start until the last date
        if (rule is WeeklyRecurrenceRule { EndDate: null, ByWeekDays.Count: 0, ByMonths.Count: 0, ByHours: null, ByMinutes: null, BySeconds: null })
        {
            var days = 7L * rule.Interval;
            var expected = Math.Min(200, Math.Min(Math.Max(1, rule.Occurrences ?? int.MaxValue), ((DateTime.MaxValue.Date - start.Date).Days / days) + 1));
            var occurrences = ev.GetOccurrences().Take(200).ToList();
            FuzzAssert.Equal(expected, occurrences.Count, "A weekly rule does not have all its occurrences");
            for (var i = 0; i < occurrences.Count; i++)
            {
                FuzzAssert.Equal(start.AddDays(i * days), occurrences[i], "An occurrence of a weekly rule is not at its interval");
            }
        }
    }

    private static void CheckOccurrences(Func<IEnumerable<DateTime>> getOccurrences, DateTime? start, int? count = null)
    {
        List<DateTime> occurrences;
        try
        {
            occurrences = [.. getOccurrences().Take(200)];
        }
        catch (NotSupportedException)
        {
            return;
        }

        for (var i = 1; i < occurrences.Count; i++)
        {
            FuzzAssert.True(occurrences[i] > occurrences[i - 1], "The occurrences are not in order");
        }

        if (start is { } first && occurrences.Count > 0)
        {
            FuzzAssert.True(occurrences.All(occurrence => occurrence >= first) || occurrences[0] != first, "An occurrence is before the start");
        }

        if (count is { } max)
        {
            FuzzAssert.True(occurrences.Count <= max, "There are more occurrences than COUNT");
        }
    }

    // The writer adds the formatted name to a card that has none, from the other names: it is compared when the card has one
    private static string DescribeCard(VCard card, bool includeFormattedName, bool hasTelephoneNumbers = false) => NormalizeLineBreaks(string.Join("\u0001",
        includeFormattedName ? card.FormattedName : null,
        card.FamilyName,
        card.GivenName,
        card.AdditionalNames,
        card.NamePrefix,
        card.NameSuffix,
        string.Join(",", card.Nicknames),
        string.Join(",", card.Emails.Select(DescribeValue)),
        string.Join(",", card.Phones.Select(phone => hasTelephoneNumbers ? DescribePhone(phone) : DescribeValue(phone))),
        string.Join(",", card.Addresses.Select(address => address + ":" + Types(address.Types) + ":" + address.Group + ":" + Parameters(address.Parameters))),
        string.Join(",", card.Urls.Select(DescribeValue)),
        card.Organization,
        string.Join(",", card.OrganizationUnits),
        card.Title,
        card.Role,
        card.Birthday?.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
        card.Note,
        card.Uid,
        string.Join(",", card.Categories),
        card.Photo is { } photo ? Convert.ToHexString(photo.Span) : null,
        string.Join(",", card.OtherProperties.Where(property => property.Name is not ("BEGIN" or "END")).Select(property => property.Group + "." + property.Name + ":" + Parameters(property.Parameters)))));

    /// <summary>The lists of a card that was not modified are written with the group, the parameters and the values of each property.</summary>
    private static void CheckLists(string text, VCard card)
    {
        var lines = Internals.ContentLineReader.Parse(text).ToList();
        if (lines.Count(line => line.Name is "BEGIN" or "END") != 2 || lines is not [{ Name: "BEGIN" }, .., { Name: "END" }])
        {
            // A nested card
            return;
        }

        foreach (var name in new[] { "NICKNAME", "CATEGORIES" })
        {
            FuzzAssert.Equal(Describe(lines, name), Describe(Internals.ContentLineReader.Parse(card.ToString()), name), "The properties " + name + " are written differently");
        }

        FuzzAssert.Equal(DescribeBirthdays(lines), DescribeBirthdays(Internals.ContentLineReader.Parse(card.ToString())), "The birthdays are written with other parameters");

        // The birthday that has a member is written before the other ones
        static string DescribeBirthdays(IEnumerable<ContentLine> lines) => string.Join("\n", lines.Where(line => line.Name == "BDAY").Select(line => NormalizeLineBreaks(line.Group + "." + Parameters(line.Parameters))).Order(StringComparer.Ordinal));

        // The line breaks are normalized before the lines are joined: a CR at the end of a value is not a part of the line break that follows it
        static string Describe(IEnumerable<ContentLine> lines, string name) => string.Join("\n", lines.Where(line => line.Name == name && line.GetValues().Count > 0).Select(line => NormalizeLineBreaks(line.Group + "." + Parameters(line.Parameters) + ":" + string.Join(",", line.GetValues()))));
    }

    /// <summary>The URLs are written without the escapes of a text.</summary>
    private static void CheckUris(string written, VCard card)
    {
        foreach (var (line, url) in Internals.ContentLineReader.Parse(written).Where(line => line.Name == "URL").Zip(card.Urls))
        {
            if (line.GetParameter("VALUE") is null && url.Value.AsSpan().IndexOfAny("\\\r\n") < 0)
            {
                FuzzAssert.Equal(url.Value, line.Value, "A URL is escaped");
            }
        }
    }

    /// <summary>The first birthday and the first identifier, which have members, have the types of the version that is written.</summary>
    private static void CheckTypes(string written, VCard card, VCardVersion version)
    {
        if (version == card.Version)
        {
            return;
        }

        var lines = Internals.ContentLineReader.Parse(written).ToList();
        if (card.Birthday is not null)
        {
            var type = lines.First(line => line.Name == "BDAY").GetParameter("VALUE");
            FuzzAssert.True(type is null || (type == "date-time" && version != VCardVersion.V40), "A birthday has the type " + type + " in " + version);
        }

        if (card.Uid is not null && version == VCardVersion.V40 && lines.First(line => line.Name == "UID").GetParameter("VALUE") is null)
        {
            var colon = card.Uid.IndexOf(':', StringComparison.Ordinal);
            FuzzAssert.True(colon > 0 && Uri.CheckSchemeName(card.Uid[..colon]), "An identifier that is not a URI has no type");
        }
    }

    /// <summary>In vCard 2.1 and 3.0, a value with the type pref does not have a larger rank than another value of the same property.</summary>
    private static void CheckPreferences(string written, VCardVersion version)
    {
        if (version == VCardVersion.V40)
        {
            return;
        }

        foreach (var property in Internals.ContentLineReader.Parse(written).Where(line => line.Name is "EMAIL" or "TEL" or "ADR" or "URL").GroupBy(line => line.Name))
        {
            var values = property.Select(line => (HasType: line.Parameters.Any(parameter => parameter.Name is null or "TYPE" && parameter.Values.Contains("pref", StringComparer.OrdinalIgnoreCase)), Rank: GetRank(line))).ToList();
            var ranks = values.Where(value => value.Rank is not null).ToList();
            FuzzAssert.True(ranks.TrueForAll(value => value.HasType == (value.Rank == ranks.Min(other => other.Rank))), "The type pref of " + property.Key + " is not on the values with the best rank in " + version);
        }

        static int? GetRank(ContentLine line)
        {
            if (!line.GetTypes().Contains("pref"))
            {
                return null;
            }

            return line.GetParameterValues("PREF") switch
            {
                [] => 1,
                [var value, ..] => int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var rank) && rank is >= 1 and <= 100 ? rank : 100,
            };
        }
    }

    // The number of properties, and the group and the parameters of each one
    private static string DescribeProperties(string text) => string.Join("\n", Internals.ContentLineReader.Parse(text).Select(line => NormalizeLineBreaks(line.Group + "." + line.Name + ":" + Parameters(line.Parameters))));

    private static string DescribeValue(VCardValue value) => value.Value + ":" + Types(value.Types) + ":" + value.Group + ":" + Parameters(value.Parameters);

    private static string DescribePhone(VCardValue phone) => phone.GetTelephoneNumber() is { } number
        ? number + ":" + Types(phone.Types) + ":" + phone.Group + ":" + Parameters(phone.Parameters.Where(parameter => parameter.Name != "VALUE"))
        : DescribeValue(phone);

    // The encoding of a value depends on the version, vCard 2.1 writes the types without a name, and the preference is written first
    private static string Parameters(IEnumerable<ContentLineParameter> parameters) => string.Join("/", parameters.Where(parameter => parameter.Name is not (null or "TYPE" or "ENCODING" or "CHARSET")).Select(parameter => parameter.ToString()).Order(StringComparer.Ordinal));

    // The writers write the line breaks of the texts as \n: a CR reads back as LF
    private static string NormalizeLineBreaks(string value) => value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    // The types are a set: their order can change, and vCard 2.1 adds the type internet to the email addresses. The line breaks are normalized before the sort: a CR and the LF it reads back as do not have the same order
    private static string Types(IEnumerable<string> types) => string.Join("/", types.Where(type => type != "internet").Select(NormalizeLineBreaks).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));

    private static IEnumerable<(string Name, byte[] Data)> GetCalendarSeeds(string extension)
    {
        var assembly = typeof(EmailFuzzTargets).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().Where(name => name.StartsWith(CalendarSeedPrefix, StringComparison.Ordinal) && name.EndsWith(extension, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var stream = FuzzResources.Open(assembly, name);
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            yield return (name[CalendarSeedPrefix.Length..], memory.ToArray());
        }
    }

    /// <summary>The cards whose groups, parameters, repeated properties and folded lines are kept.</summary>
    private static IEnumerable<(string Name, byte[] Data)> GetCardSeeds()
    {
        string[] cards =
        [
            "VERSION:3.0\r\nFN:Ann\r\nN:Lee;Ann;Philip,Paul;;\r\nitem1.TEL;TYPE=cell:+1 555 0100\r\nitem1.X-ABLABEL:Private line\r\nORG;LANGUAGE=en:One;Sales;;Europe\r\nORG:Two\r\nTITLE:CTO\r\nTITLE:Founder\r\nBDAY;VALUE=date-time:1980-05-06T10:20:30-05:00",
            "VERSION:4.0\r\nFN:Ann\r\nNICKNAME:A\r\nCATEGORIES;LANGUAGE=en:Work,A\\,B\r\nitem1.CATEGORIES;LANGUAGE=fr:Travail\r\nitem2.NICKNAME;LANGUAGE=fr:B",
            "VERSION:4.0\r\nFN:Ann\r\nEMAIL;PREF=1:a@example.com\r\nEMAIL;PREF=2:b@example.com\r\nTEL;VALUE=uri;TYPE=home:tel:+33-1\r\nADR;LABEL=\"1 Rue, Paris\";GEO=\"geo:1,2\":;;1 Rue,Bis;Paris;;;",
            "VERSION:2.1\r\nFN:Ann\r\nNOTE:one two\r\n three\r\nTITLE;ENCODING=QUOTED-PRINTABLE:Caf=C3=A9=\r\n au=0D=0Alait\r\nPHOTO;ENCODING=BASE64;PNG:AAEC\r\n  AwQF\r\n\r\nKEY;BASE64:AAEC\r\n AwQF",
            "VERSION:2.1\r\nFN:Ann\r\nURL:https://example.com/a/very/long/address/that/does/not/fit/on/a/single/line/of/75/bytes\r\nADR;WORK:;;1\\,2;Paris;;;",
            "VERSION:4.0\r\nFN:Ann\r\nTEL;VALUE=uri:tel:+1555;ext=42\r\nTEL:1\\,2\r\nURL:https://example.com/a,b;c\r\nURL;VALUE=text:a\\,b\r\nUID;VALUE=uri:https://example.com/a,b",
            "VERSION:4.0\r\nFN:Ann\r\nBDAY;VALUE=text:20260101\r\nBDAY;VALUE=date-and-or-time:20000102T12-05\r\nUID:internal-42",
            "VERSION:3.0\r\nFN:Ann\r\nBDAY;VALUE=date-time:2000-01-02T12:00:00.5Z\r\nUID:internal-42",
            "VERSION:4.0\r\nFN:Ann\r\nEMAIL;PREF=2:b@example.com\r\nEMAIL;PREF=1:a@example.com\r\nEMAIL:c@example.com\r\nTEL;PREF=30;VALUE=uri:tel:+1%2D555;ext=4\r\nTEL;PREF=20;VALUE=uri:sip:a@example.com",
        ];
        for (var i = 0; i < cards.Length; i++)
        {
            yield return FuzzSeed.FromText("card-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), "BEGIN:VCARD\r\n" + cards[i] + "\r\nEND:VCARD\r\n");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetEventSeeds()
    {
        const string DailyObservance = "BEGIN:STANDARD\r\nDTSTART:19990101T000000\r\nTZOFFSETFROM:+0100\r\nTZOFFSETTO:+0100\r\nRRULE:FREQ=DAILY\r\nEND:STANDARD\r\n";
        const string TimeZone = "BEGIN:VTIMEZONE\r\nTZID:T\r\n" + DailyObservance + "END:VTIMEZONE\r\n";
        const string Start = "UID:a\r\nDTSTART:20260101T090000Z\r\nDTEND:20260101T100000Z\r\n";
        (string Name, string Components)[] seeds =
        [
            ("observances", "BEGIN:VEVENT\r\nUID:a\r\nDTSTART;TZID=T:20260101T090000\r\nEXDATE:20260102T080000Z\r\nEXDATE:20260103T080000Z\r\nEXDATE:20260104T080000Z\r\nEND:VEVENT\r\nBEGIN:VTIMEZONE\r\nTZID:T\r\n" + DailyObservance + DailyObservance + DailyObservance + "END:VTIMEZONE\r\n"),
            ("interval-daily", "METHOD:REQUEST\r\nBEGIN:VEVENT\r\n" + Start + "RRULE:FREQ=DAILY;INTERVAL=134217728\r\nEND:VEVENT\r\n"),
            ("interval-negative", "BEGIN:VEVENT\r\n" + Start + "RRULE:FREQ=DAILY;INTERVAL=1500000\r\nEND:VEVENT\r\n"),
            ("interval-yearly", "BEGIN:VEVENT\r\n" + Start + "RRULE:FREQ=YEARLY;INTERVAL=1073741824\r\nEND:VEVENT\r\n"),
            ("first-year", "BEGIN:VEVENT\r\nDTSTART:00010101T000000Z\r\nRRULE:FREQ=WEEKLY;WKST=SU\r\nEND:VEVENT\r\n"),
            ("period", TimeZone + "BEGIN:VEVENT\r\nDTSTART;TZID=T:20260101T090000\r\nRDATE;VALUE=PERIOD;TZID=T:20260102T090000/PT1H,20260103T090000/20260103T100000\r\nEND:VEVENT\r\n"),
            ("deleted", "BEGIN:VEVENT\r\n" + Start + "RRULE:FREQ=DAILY;COUNT=5\r\nEXDATE:20260104T090000Z,20260102T090000Z,20260102T090000Z\r\nRDATE:20260103T150000Z\r\nEND:VEVENT\r\n"),
            ("modified", "METHOD:REQUEST\r\n" + TimeZone + "BEGIN:VEVENT\r\nUID:a\r\nDTSTART;TZID=T:20260101T090000\r\nRRULE:FREQ=DAILY;COUNT=5\r\nEND:VEVENT\r\nBEGIN:VEVENT\r\nUID:a\r\nRECURRENCE-ID;TZID=T:20260102T090000\r\nDTSTART:20260102T130000Z\r\nSUMMARY:Moved\r\nEND:VEVENT\r\nBEGIN:VEVENT\r\nUID:a\r\nRECURRENCE-ID:20260103T080000Z\r\nDTSTART:20260103T080000Z\r\nSTATUS:CANCELLED\r\nEND:VEVENT\r\n"),
            ("same-uid", TimeZone + "BEGIN:VEVENT\r\nUID:a\r\nDTSTART;TZID=T:20260101T090000\r\nRRULE:FREQ=DAILY;COUNT=5\r\nEND:VEVENT\r\nBEGIN:VEVENT\r\n" + Start + "RRULE:FREQ=DAILY;COUNT=5\r\nEND:VEVENT\r\nBEGIN:VEVENT\r\nUID:a\r\nRECURRENCE-ID;VALUE=DATE:20260103\r\nDTSTART:20260103T130000Z\r\nSEQUENCE:1\r\nEND:VEVENT\r\nBEGIN:VEVENT\r\nUID:a\r\nRECURRENCE-ID:20260103T090000Z\r\nDTSTART:20260103T140000Z\r\nEND:VEVENT\r\n"),
            ("folded-without-value", "X-A;B=\r\n =\r\n =\r\n ;ENCODING=QUOTED-PRINTABLE:a=\r\nb\r\n"),
            ("cancelled-without-start", "BEGIN:VEVENT\r\n" + Start + "RRULE:FREQ=DAILY;COUNT=5\r\nEND:VEVENT\r\nBEGIN:VEVENT\r\nUID:a\r\nRECURRENCE-ID:20260103T090000Z\r\nSTATUS:CANCELLED\r\nEND:VEVENT\r\n"),
            ("modified-offset-change", "BEGIN:VTIMEZONE\r\nTZID:T\r\nBEGIN:STANDARD\r\nDTSTART:20251026T030000\r\nTZOFFSETFROM:+0200\r\nTZOFFSETTO:+0100\r\nEND:STANDARD\r\nBEGIN:DAYLIGHT\r\nDTSTART:20260329T020000\r\nTZOFFSETFROM:+0100\r\nTZOFFSETTO:+0200\r\nEND:DAYLIGHT\r\nEND:VTIMEZONE\r\nBEGIN:VEVENT\r\nUID:a\r\nDTSTART;TZID=T:20260327T090000\r\nRRULE:FREQ=DAILY;COUNT=5\r\nEND:VEVENT\r\nBEGIN:VEVENT\r\nUID:a\r\nRECURRENCE-ID;TZID=T:20260329T090000\r\nDTSTART;TZID=T:20260329T013000\r\nDTEND;TZID=T:20260329T043000\r\nEND:VEVENT\r\n"),
            ("all-day", "BEGIN:VEVENT\r\nDTSTART;VALUE=DATE:20260101\r\nRRULE:FREQ=DAILY;UNTIL=20260105\r\nBEGIN:VALARM\r\nTRIGGER;RELATED=END:-PT15M\r\nEND:VALARM\r\nEND:VEVENT\r\n"),
            ("nth-days", "BEGIN:VEVENT\r\nDTSTART:20240101T100000Z\r\nRRULE:FREQ=MONTHLY;BYDAY=1MO,1TU;COUNT=4\r\nEND:VEVENT\r\n"),
            ("absolute-alarm", "BEGIN:VEVENT\r\n" + Start + "BEGIN:VALARM\r\nTRIGGER;VALUE=DATE-TIME:20260101T100000Z\r\nEND:VALARM\r\nBEGIN:VALARM\r\nTRIGGER;VALUE=DATE-TIME:20260101T080000Z\r\nEND:VALARM\r\nEND:VEVENT\r\n"),
            ("nominal-duration", "BEGIN:VTIMEZONE\r\nTZID:T\r\nBEGIN:STANDARD\r\nDTSTART:20251026T030000\r\nTZOFFSETFROM:+0200\r\nTZOFFSETTO:+0100\r\nEND:STANDARD\r\nBEGIN:DAYLIGHT\r\nDTSTART:20260329T020000\r\nTZOFFSETFROM:+0100\r\nTZOFFSETTO:+0200\r\nEND:DAYLIGHT\r\nEND:VTIMEZONE\r\nBEGIN:VEVENT\r\nUID:a\r\nDTSTART;TZID=T:20260328T120000\r\nDURATION:P1D\r\nRRULE:FREQ=WEEKLY;COUNT=3\r\nEND:VEVENT\r\n"),
            ("task", TimeZone + "BEGIN:VTODO\r\nDTSTART:20260104T230000Z\r\nDUE;TZID=T:20260105T000000\r\nEND:VTODO\r\n"),
        ];
        foreach (var (name, components) in seeds)
        {
            yield return FuzzSeed.FromText("event-" + name, "BEGIN:VCALENDAR\r\nVERSION:2.0\r\n" + components + "END:VCALENDAR\r\n");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetTimeZoneSeeds()
    {
        string[] events =
        [
            "DTSTART;TZID=Test:20261024T023000\r\nRRULE:FREQ=DAILY;UNTIL=20261025T010000Z",
            "DTSTART;TZID=Test:20260329T023000\r\nRRULE:FREQ=DAILY;COUNT=2\r\nEXDATE:20260330T003000Z\r\nRDATE:20260401T080000Z",
        ];
        string[] parts = ["", ";BYHOUR=2", ";BYHOUR=3", ";UNTIL=20260329T010000Z"];
        for (var i = 0; i < events.Length; i++)
        {
            for (var j = 0; j < parts.Length; j++)
            {
                yield return FuzzSeed.FromText($"time-zone-{i}-{j}",
                    "BEGIN:VCALENDAR\r\nBEGIN:VTIMEZONE\r\nTZID:Test\r\n" +
                    "BEGIN:STANDARD\r\nDTSTART:20201025T030000\r\nTZOFFSETFROM:+0200\r\nTZOFFSETTO:+0100\r\nRRULE:FREQ=YEARLY;BYMONTH=10;BYDAY=-1SU\r\nEND:STANDARD\r\n" +
                    $"BEGIN:DAYLIGHT\r\nDTSTART:20200329T020000\r\nTZOFFSETFROM:+0100\r\nTZOFFSETTO:+0200\r\nRRULE:FREQ=YEARLY;BYMONTH=3;BYDAY=-1SU{parts[j]}\r\nEND:DAYLIGHT\r\n" +
                    $"END:VTIMEZONE\r\nBEGIN:VEVENT\r\n{events[i]}\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n");
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetRecurrenceRuleSeeds()
    {
        string[] rules =
        [
            "20260115T090000\nFREQ=WEEKLY;BYDAY=MO,WE;COUNT=10",
            "20260131T090000\nFREQ=MONTHLY;BYMONTHDAY=-1;COUNT=12",
            "20260115T090000\nFREQ=MONTHLY;BYDAY=MO,TU,WE,TH,FR;BYSETPOS=-1;COUNT=12",
            "19700329T020000\nFREQ=YEARLY;BYMONTH=3;BYDAY=-1SU",
            "20280229T080000\nFREQ=YEARLY;COUNT=5",
            "20260115\nFREQ=DAILY;INTERVAL=3;UNTIL=20260401",
            "20960229T000000\nFREQ=DAILY;BYMONTH=2;BYMONTHDAY=29;COUNT=2",
            "20260115T090000\nFREQ=DAILY;BYMONTH=2;BYMONTHDAY=30",
            "20260115T090000\nFREQ=WEEKLY;BYDAY=1MO",
            "20260115T090000\nFREQ=DAILY;BYMONTH=1;BYMONTH=1;BYMONTH=1",
            "20130210T090000\nRSCALE=CHINESE;FREQ=YEARLY",
            "20260131T090000\nRSCALE=GREGORIAN;FREQ=MONTHLY;SKIP=FORWARD",
            "99991224T090000\nFREQ=WEEKLY;COUNT=2",
            "99991126T090000\nFREQ=MONTHLY;BYDAY=-1FR;COUNT=2",
            "00010101T000000\nFREQ=WEEKLY;WKST=SU;COUNT=3",
            "20260115T090000\nFREQ=DAILY;COUNT=5;UNTIL=20260201",
            "20260115T090000\nFREQ=DAILY;BYHOUR=9,17;BYMINUTE=30;COUNT=5",
            "20260115T090000\nFREQ=HOURLY;INTERVAL=5;COUNT=5",
            "20260115T090000\nFREQ=YEARLY;BYWEEKNO=20;BYDAY=MO",
            "20260115T090000\nFREQ=YEARLY;BYYEARDAY=-1,100",
            "20260115T090000\nFREQ=WEEKLY;BYMONTHDAY=13",
            "20260115T090000\nFREQ=DAILY; BYDAY=MO, TU;UNTIL=20260201T235960Z;X-A=1",
        ];

        for (var i = 0; i < rules.Length; i++)
        {
            yield return ("rule-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), FuzzText.Encode(rules[i]));
        }

        // The rules of the tests of python-dateutil: name, start, rule and occurrences, separated by tabulations
        using var stream = FuzzResources.Open(typeof(EmailFuzzTargets).Assembly, "TestData/Rules/dateutil-rrule.tsv");
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            var fields = line.Split('\t');
            yield return ("dateutil-" + fields[0], FuzzText.Encode(fields[1] + "\n" + fields[2]));
        }
    }
}
