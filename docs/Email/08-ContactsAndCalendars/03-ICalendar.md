---
title: iCalendar
description: Read and write iCalendar objects (.ics), convert their times with their time zones, expand their recurrence rules, and convert them to and from the appointments and tasks of Outlook.
---

An iCalendar object (`.ics`, [RFC 5545]) is a calendar of events, to-dos and time zones. [VCalendar](cref:Meziantou.Framework.Email.Calendar.VCalendar) reads and writes it:

<!-- ref:../../../tests/Meziantou.Framework.Email.Tests/CalendarTests.cs;region=VCalendar_Usage;format=md-fenced-code-block;dedent=true -->
```csharp
var calendar = VCalendar.Load(path).Single();
var meeting = calendar.Events.First();
Assert.Equal("Weekly meeting", meeting.Summary);
Assert.Equal("Room 1; building A", meeting.Location);

// The start is 9:00 in Paris: the time zone of the calendar converts it to UTC
Assert.Equal(new DateTime(2026, 1, 5, 8, 0, 0, DateTimeKind.Utc), meeting.Start!.Value.ToUtc(calendar));
Assert.Equal(new DateTime(2026, 1, 5, 9, 0, 0), meeting.GetOccurrences().First());

var created = new VCalendar();
var ev = created.Add(new VEvent
{
    Uid = "launch@example.com",
    Summary = "Launch",
    Start = CalendarDateTime.FromUtc(new DateTime(2026, 6, 1, 14, 0, 0, DateTimeKind.Utc)),
    Duration = TimeSpan.FromHours(1),
    RecurrenceRule = RecurrenceRule.Parse("FREQ=WEEKLY;COUNT=4"),
});
var text = created.ToString();
```
<!-- endref -->

## Components and properties

A calendar is a tree of [CalendarComponent](cref:Meziantou.Framework.Email.Calendar.CalendarComponent): each one has its properties, in their order, and its components. [VEvent](cref:Meziantou.Framework.Email.Calendar.VEvent), [VTodo](cref:Meziantou.Framework.Email.Calendar.VTodo) and [VTimeZone](cref:Meziantou.Framework.Email.Calendar.VTimeZone) read and write their properties through it (summary, description, location, start, end, duration, attendees, categories, status, progress...), so that a calendar written back keeps the properties and the components they do not know, such as the alarms (`VALARM`). A calendar read and written without changes keeps its properties as they were; the writer folds the lines longer than 75 bytes. A line break (CRLF, LF or a lone CR) cannot end a line early: the writer writes it as `\n` in all the values, the ones set with [SetValue](cref:Meziantou.Framework.Email.Calendar.CalendarComponent.SetValue) included, and as `^n` in the parameters ([RFC 6868]). The reader decodes the values in quoted-printable (vCard 2.1 and vCalendar 1.0) as the vCard reader does: a `=` at the end of a line continues the value on the next line only in these values, and stays in the other values.

The names of the properties, of the parameters and of the components cannot have a line break, and neither can the [group](cref:Meziantou.Framework.Email.ContentLine.Group) of a property: they throw an `ArgumentException`.

## Dates and time zones

[CalendarDateTime](cref:Meziantou.Framework.Email.Calendar.CalendarDateTime) is a date (an all-day event), a time in UTC, a local time in a time zone (`TZID`) or a floating time. [ToUtc](cref:Meziantou.Framework.Email.Calendar.CalendarDateTime.ToUtc) converts a local time with the definition of its time zone in the calendar ([VTimeZone.GetUtcOffset](cref:Meziantou.Framework.Email.Calendar.VTimeZone.GetUtcOffset)): the observances `STANDARD` and `DAYLIGHT`, their offsets and the rules of their onsets. The library does not use the time zones of the operating system: a time zone the calendar does not define gives no time in UTC. As [RFC 5545] 3.3.5 requires, a local time that a transition skips has the offset before the transition, and a local time that a transition repeats is the first one. The second 60 of a leap second is read as the second 59. Two [CalendarDateTime](cref:Meziantou.Framework.Email.Calendar.CalendarDateTime) are equal when they have the same type, the same value and the same time zone: 9:00 in UTC is not equal to the floating time 9:00.

The rules of the onsets have the support of the [recurrences](#recurrences), with at most one onset a day. The other rules (a frequency of less than a day, several values in `BYHOUR`, `BYMINUTE` or `BYSECOND`) throw a `NotSupportedException`, rather than give a wrong offset. So does a time zone with more than 10,000 onsets before the time, in all its observances, such as a daily rule over decades, or with many rules that have almost no onset: the onsets are searched from the `DTSTART` of the observances, once for all the times of the calendar. [EmailMessage.ToMapiBuilder](cref:Meziantou.Framework.Email.EmailMessage.ToMapiBuilder) does not throw in this case: it creates a message that is not a meeting message.

A [Duration](cref:Meziantou.Framework.Email.Calendar.VEvent.Duration) is an integer number of seconds: setting a duration with a fraction of a second throws an `ArgumentException`. A malformed duration (`P1W1D`, `PT2M1H`), or one that a `TimeSpan` cannot hold, is read as `null`. The days and the weeks of a duration are nominal, and its hours, minutes and seconds are exact ([RFC 5545] 3.3.6): an event of `P1D` that starts at 9:00 in a time zone ends at 9:00 the next day, even when the offset changes in the meantime, while an event of `PT24H` ends 24 hours later. A `TimeSpan` does not have this difference: the property reads a day as 24 hours, and writes 24 hours as `P1D`. To write an exact duration of a day or more, set the text of the property (`ev.SetValue("DURATION", "PT24H")`), or set the [End](cref:Meziantou.Framework.Email.Calendar.VEvent.End) of the event.

## Recurrences

[VEvent.RecurrenceRule](cref:Meziantou.Framework.Email.Calendar.VEvent.RecurrenceRule) is the rule of `RRULE`, a [RecurrenceRule](cref:Meziantou.Framework.Scheduling.RecurrenceRule) of the `Meziantou.Framework.Scheduling` package, whose pages describe [the parts of a rule](../../Scheduling/03-RecurrenceRules.md). [VEvent.GetOccurrences](cref:Meziantou.Framework.Email.Calendar.VEvent.GetOccurrences) returns the occurrences of the event, as many as they are enumerated:

<!-- ref:../../../tests/Meziantou.Framework.Email.Tests/CalendarTests.cs;region=VEvent_GetOccurrences;format=md-fenced-code-block;dedent=true -->
```csharp
var ev = new VEvent
{
    Start = new CalendarDateTime(new DateTime(2026, 1, 15, 17, 0, 0)),
    RecurrenceRule = RecurrenceRule.Parse("FREQ=MONTHLY;BYDAY=-1FR;COUNT=3"),
};

// The start of the event is its first occurrence, and counts in COUNT, even when it is not a last Friday
Assert.Equal([new DateTime(2026, 1, 15, 17, 0, 0), new DateTime(2026, 1, 30, 17, 0, 0), new DateTime(2026, 2, 27, 17, 0, 0)], ev.GetOccurrences());
```
<!-- endref -->

- The start (`DTSTART`) is the first occurrence, as [RFC 5545] 3.8.5.3 requires, even when the rule does not give it. [RecurrenceRule.GetNextOccurrences](cref:Meziantou.Framework.Scheduling.RecurrenceRule.GetNextOccurrences) returns only the dates of the rule.
- All the frequencies and the parts of [RFC 5545] are supported. `BYHOUR`, `BYMINUTE` and `BYSECOND` are ignored when the start is a date.
- A malformed rule (`COUNT` with `UNTIL`, a part twice, a position in `BYDAY` of a weekly rule...) is read as `null`, and the event has one occurrence.
- A rule that repeats but cannot be evaluated is also read as `null`, and [GetOccurrences](cref:Meziantou.Framework.Email.Calendar.VEvent.GetOccurrences) throws a `NotSupportedException`, so that the event does not look like an event without a recurrence: another calendar (`RSCALE=CHINESE`, [RFC 7529]), an unknown part, or a part that [RFC 5545] forbids, such as `BYMONTHDAY` in a weekly rule. So does a frequency of less than a day when the start is a date.
- Setting a rule whose parts cannot be used together, such as `COUNT` and `UNTIL`, throws an `ArgumentException`.
- A rule can have years without an occurrence (February 29 that is a Monday). The occurrences of a rule that can never have another one (February 30) end.
- [VEvent.GetOccurrences](cref:Meziantou.Framework.Email.Calendar.VEvent.GetOccurrences) adds the dates of `RDATE`, also those before the start and the starts of the periods (`VALUE=PERIOD`), and removes the dates of `EXDATE`. The occurrences are in the basis of the start: in UTC, local in its time zone, or floating. The dates in UTC or in another time zone are converted to the time zone of the start. They keep their local time when one of the two is floating, or when the calendar does not define its time zone.
- An occurrence whose local time is skipped by a transition of its time zone is kept, and its time in UTC has the offset before the transition: an occurrence at 2:30 in Paris on March 29, 2026 is at 1:30 in UTC, which is 3:30 in Paris. [RFC 5545] 3.3.10 says to ignore such an occurrence and not to count it, but the library keeps it, as [Meziantou.Framework.Scheduling](../../Scheduling/05-TimeZones.md) does.
- An `UNTIL` in UTC is compared with the times of the occurrences in UTC, also around the transitions of the time zone.

## Appointments and tasks of Outlook

[VCalendar.AddAppointment](cref:Meziantou.Framework.Email.Calendar.VCalendar.AddAppointment) adds a [MapiAppointment](cref:Meziantou.Framework.Email.Mapi.MapiAppointment) as an event: its times, its attendees, its reminder as an alarm, and its recurrence as a rule, the dates of its deleted occurrences as `EXDATE`, and an event per modified occurrence (`RECURRENCE-ID`). [VEvent.ToMapiAppointmentBuilder](cref:Meziantou.Framework.Email.Calendar.VEvent.ToMapiAppointmentBuilder) creates the builder of an appointment, with a recurrence when Outlook can represent the rule: daily, weekly, monthly on a day or on the nth day of the week, or yearly, without `BYSETPOS` except to choose the nth day of the week, with an interval of at most 999 days, 99 weeks or 99 months, and a start from 1601 to 4500. The days of a yearly rule without `BYMONTH` are the ones of the year ([RFC 5545] 3.3.10): `BYDAY=4SU` is the fourth Sunday of the year, and `BYMONTHDAY=15` is a day of each month. Outlook repeats a day of one month, so such a rule gives a recurrence only for the first to fourth days of the week of the year when the event starts in January, and for the last one when it starts in December. Several days of the week that have a position (`BYDAY=1MO,1TU`) give no recurrence either: Outlook has only the first of them in the month. [VCalendar.AddTask](cref:Meziantou.Framework.Email.Calendar.VCalendar.AddTask) and [VTodo.ToMapiTaskBuilder](cref:Meziantou.Framework.Email.Calendar.VTodo.ToMapiTaskBuilder) convert the tasks. The start and the due date of a task are days: the ones of the local times of the to-do.

The end of the appointment is the one of the event, or its start plus its duration, whose days are [nominal](#dates-and-time-zones). The occurrences of a series have the duration of the event, or the time between its start and its end.

The reminder of the appointment is the first alarm (`VALARM`) of the event that does not fire after its start. An alarm relative to the start or to the end is kept, and an alarm at a given time (`TRIGGER;VALUE=DATE-TIME`, in UTC or in a time zone of the calendar) becomes the time between the alarm and the start ([MS-OXCICAL]). The reminder of a series is relative to each occurrence: such an alarm, which fires once, becomes a reminder of each occurrence.

An appointment with a malformed recurrence throws an [InvalidEmailDataException](cref:Meziantou.Framework.Email.InvalidEmailDataException), and the calendar is not modified.

### Time zones

The times of an appointment without a recurrence are in UTC. The pattern of a recurring appointment is in local times, so that its occurrences keep their time and their day of the week when the offset of the time zone changes:

- [AddAppointment](cref:Meziantou.Framework.Email.Calendar.VCalendar.AddAppointment) writes the times of a recurring appointment in its time zone (`TZID`), and adds the definition of the time zone (`VTIMEZONE`) to the calendar, once per time zone. An appointment without a time zone has a definition with a fixed offset, the one of its first occurrence (`UTC+01:00`). The times stay in UTC when the time zone is UTC. The dates of an all-day appointment have no time zone.
- [ToMapiAppointmentBuilder](cref:Meziantou.Framework.Email.Calendar.VEvent.ToMapiAppointmentBuilder) stores the time zone of the start of a recurring event in the appointment: its offsets, and the yearly rules of its two transitions at the start of the event. Outlook has a single rule per transition, a day of the week in a month: a time zone with other transitions is stored with the fixed offset of the start. The time zone of a start in UTC, of a date, of a floating time and of a time zone the calendar does not define is UTC.

### Modified occurrences

The event of a modified occurrence has the description, the categories, the organizer, the attendees, the transparency and the alarm of the series, since an event of iCalendar does not inherit them. The subject, the location, the free or busy status, the reminder and the all-day status of the occurrence replace the ones of the series. The body of an occurrence that has its own is not read: its event has the description of the series. When these copies would be larger than 64 MB in total, the events of the modified occurrences have no description and no attendees.

[ToMapiAppointmentBuilder](cref:Meziantou.Framework.Email.Calendar.VEvent.ToMapiAppointmentBuilder) converts the events of the calendar with the same `UID` and a `RECURRENCE-ID` to the modified occurrences of the appointment, with their times, subject, location, status and reminder. The occurrences with `STATUS:CANCELLED` are deleted. The description and the attendees of an occurrence are not converted. The events and the dates of `EXDATE` that are not an occurrence of the rule are ignored.

The pattern of Outlook has no additional dates: the dates of `RDATE` are not converted. Create an appointment for each of these dates when you need them.

The `UID` of an event is kept in the global object identifier of the appointment, as Exchange stores it ([MS-OXCICAL]): [MapiAppointment.Uid](cref:Meziantou.Framework.Email.Mapi.MapiAppointment.Uid) is the `UID` an event had, or the hexadecimal identifier Outlook created, and [Sequence](cref:Meziantou.Framework.Email.Mapi.MapiAppointment.Sequence) is its `SEQUENCE`.

## Meeting invitations

An invitation is a calendar with a method (iTIP, [RFC 5546]), sent in an email as a `text/calendar` part (iMIP, [RFC 6047]). Outlook stores it as a meeting message ([MS-OXOCAL]), a [MapiMeetingMessage](cref:Meziantou.Framework.Email.Mapi.MapiMeetingMessage):

| Method | Meeting message | Class |
| --- | --- | --- |
| `REQUEST` | An invitation or an update | `IPM.Schedule.Meeting.Request` |
| `CANCEL` | A cancellation | `IPM.Schedule.Meeting.Canceled` |
| `REPLY` with `PARTSTAT=ACCEPTED` | An acceptance | `IPM.Schedule.Meeting.Resp.Pos` |
| `REPLY` with `PARTSTAT=TENTATIVE` | A tentative acceptance | `IPM.Schedule.Meeting.Resp.Tent` |
| `REPLY` with `PARTSTAT=DECLINED` | A refusal | `IPM.Schedule.Meeting.Resp.Neg` |

[VCalendar.ToMapiMeetingMessageBuilder](cref:Meziantou.Framework.Email.Calendar.VCalendar.ToMapiMeetingMessageBuilder) converts an invitation to a [MapiMeetingMessageBuilder](cref:Meziantou.Framework.Email.Mapi.MapiMeetingMessageBuilder), and [VCalendar.AddMeetingMessage](cref:Meziantou.Framework.Email.Calendar.VCalendar.AddMeetingMessage) converts a meeting message back:

<!-- ref:../../../tests/Meziantou.Framework.Email.Tests/CalendarTests.cs;region=MapiMeetingMessageBuilder_Usage;format=md-fenced-code-block;dedent=true -->
```csharp
var invitation = VCalendar.Parse("""
    BEGIN:VCALENDAR
    VERSION:2.0
    PRODID:-//Example//Example//EN
    METHOD:REQUEST
    BEGIN:VEVENT
    UID:meeting-42@example.com
    SEQUENCE:1
    DTSTAMP:20260301T080000Z
    DTSTART:20260302T090000Z
    DTEND:20260302T100000Z
    SUMMARY:Project review
    LOCATION:Room 1
    ORGANIZER;CN=Alice:mailto:alice@example.com
    ATTENDEE;CN=Bob;ROLE=REQ-PARTICIPANT:mailto:bob@example.com
    END:VEVENT
    END:VCALENDAR
    """)[0];

// The invitation as a meeting request of Outlook
var request = Assert.IsType<MapiMeetingMessage>(MsgFile.Load(MsgFile.ToByteArray(invitation.ToMapiMeetingMessageBuilder())));
Assert.Equal(MapiMeetingMessageType.Request, request.MeetingMessageType);
Assert.Equal("IPM.Schedule.Meeting.Request", request.MessageClass);
Assert.Equal("meeting-42@example.com", request.Uid);
Assert.Equal("alice@example.com", request.SenderEmailAddress);
Assert.Equal("bob@example.com", request.Recipients.Single().EmailAddress);

// And back as an invitation
var calendar = new VCalendar();
var meeting = calendar.AddMeetingMessage(request);
Assert.Equal("REQUEST", calendar.Method);
Assert.Equal("meeting-42@example.com", meeting.Uid);
Assert.Equal(1, meeting.Sequence);
```
<!-- endref -->

The organizer of an invitation is the sender of the meeting message, and its attendees are the recipients. A response is sent by an attendee to the organizer: its sender is the attendee, and its recipient the organizer. [EmailMessage.CalendarBody](cref:Meziantou.Framework.Email.EmailMessage.CalendarBody) is the `text/calendar` part of an email: [ToMapiBuilder](cref:Meziantou.Framework.Email.EmailMessage.ToMapiBuilder) converts an email with an invitation to a meeting message, and [FromMapi](cref:Meziantou.Framework.Email.EmailMessage.FromMapi) converts a meeting message to an email with its invitation, which [ToMime](cref:Meziantou.Framework.Email.EmailMessage.ToMime) writes as an alternative with its method (`text/calendar; method=REQUEST`).

[RFC 5545]: https://www.rfc-editor.org/rfc/rfc5545
[RFC 5546]: https://www.rfc-editor.org/rfc/rfc5546
[RFC 6047]: https://www.rfc-editor.org/rfc/rfc6047
[RFC 6868]: https://www.rfc-editor.org/rfc/rfc6868
[RFC 7529]: https://www.rfc-editor.org/rfc/rfc7529
[MS-OXOCAL]: https://learn.microsoft.com/openspecs/exchange_server_protocols/ms-oxocal
[MS-OXCICAL]: https://learn.microsoft.com/openspecs/exchange_server_protocols/ms-oxcical
