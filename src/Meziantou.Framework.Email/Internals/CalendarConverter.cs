using System.Security.Cryptography;
using System.Text;

namespace Meziantou.Framework.Email.Internals;

/// <summary>Converts the appointments, tasks and contacts of Outlook to and from iCalendar and vCard.</summary>
internal static class CalendarConverter
{
    // [MS-OXCICAL] 2.1.3.1.1.20.62: this number of minutes is the default reminder, which is 15 minutes
    private const int DefaultReminderDelta = 0x5AE980E1;
    private const int DefaultReminderMinutes = 15;

    // The properties of a series that are written in the event of each of its modified occurrences: up to this number of characters
    private const long MaxCopiedLength = 64 * 1024 * 1024;

    // A recurrence with more occurrences, or with an occurrence after the last year of Outlook, never ends
    private const int MaxOccurrences = 100_000;
    private const int MaxYear = 4500;

    public static VCard ToVCard(MapiContact contact)
    {
        var card = new VCard
        {
            FormattedName = contact.DisplayName,
            FamilyName = contact.Surname,
            GivenName = contact.GivenName,
            AdditionalNames = contact.MiddleName,
            NamePrefix = contact.DisplayNamePrefix,
            NameSuffix = contact.Generation,
            Organization = contact.CompanyName,
            Title = contact.JobTitle,
            Birthday = contact.Birthday is { } birthday ? GetDate(birthday) : null,
            Note = contact.Body,
        };

        if (contact.Nickname is { } nickname)
        {
            card.Nicknames.Add(nickname);
        }

        if (contact.DepartmentName is { } department)
        {
            card.OrganizationUnits.Add(department);
        }

        var first = true;
        foreach (var email in contact.EmailAddresses)
        {
            card.Emails.Add(first ? new VCardValue(email, "internet", "pref") : new VCardValue(email, "internet"));
            first = false;
        }

        AddPhone(card, contact.BusinessTelephoneNumber, "work", "voice");
        AddPhone(card, contact.HomeTelephoneNumber, "home", "voice");
        AddPhone(card, contact.MobileTelephoneNumber, "cell", "voice");
        AddPhone(card, contact.BusinessFaxNumber, "work", "fax");
        AddAddress(card, contact.BusinessAddress, "work");
        AddAddress(card, contact.HomeAddress, "home");
        if (contact.BusinessHomePage is { } work)
        {
            card.Urls.Add(new VCardValue(work, "work"));
        }

        if (contact.PersonalHomePage is { } personal)
        {
            card.Urls.Add(new VCardValue(personal, "home"));
        }

        foreach (var category in contact.Categories)
        {
            card.Categories.Add(category);
        }

        return card;
    }

    public static MapiContactBuilder ToContact(VCard card)
    {
        var builder = new MapiContactBuilder
        {
            DisplayName = card.FormattedName,
            Surname = card.FamilyName,
            GivenName = card.GivenName,
            MiddleName = card.AdditionalNames,
            Nickname = card.Nicknames.FirstOrDefault(),
            CompanyName = card.Organization,
            DepartmentName = card.OrganizationUnits.FirstOrDefault(),
            JobTitle = card.Title,
            Birthday = card.Birthday?.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
            Body = card.Note,
        };

        builder.Properties.SetValue(PropertyIds.DisplayNamePrefix, MapiPropertyType.Unicode, card.NamePrefix);
        builder.Properties.SetValue(PropertyIds.Generation, MapiPropertyType.Unicode, card.NameSuffix);
        var emails = card.Emails.OrderBy(email => VCard.GetPreferenceRank(email.Types, email.Parameters)).Select(email => email.Value).ToList();
        builder.Email1Address = emails.ElementAtOrDefault(0);
        builder.Email2Address = emails.ElementAtOrDefault(1);
        builder.Email3Address = emails.ElementAtOrDefault(2);
        var faxes = card.Phones.Where(phone => phone.HasType("fax")).ToList();
        builder.Properties.SetValue(PropertyIds.BusinessFaxNumber, MapiPropertyType.Unicode, (faxes.Find(fax => !fax.HasType("home")) ?? faxes.FirstOrDefault()) is { } fax ? GetNumber(fax) : null);
        foreach (var phone in card.Phones.Where(phone => !phone.HasType("fax") && !phone.HasType("pager")))
        {
            if (phone.HasType("cell"))
            {
                builder.MobileTelephoneNumber ??= GetNumber(phone);
            }
            else if (phone.HasType("home"))
            {
                builder.HomeTelephoneNumber ??= GetNumber(phone);
            }
            else
            {
                builder.BusinessTelephoneNumber ??= GetNumber(phone);
            }
        }

        var hasHomeAddress = false;
        var hasBusinessAddress = false;
        foreach (var address in card.Addresses)
        {
            if (address.HasType("home") ? hasHomeAddress : hasBusinessAddress)
            {
                continue;
            }

            var postal = new MapiPostalAddress
            {
                Street = string.Join("\n", new[] { address.PostOfficeBox, address.ExtendedAddress, address.Street }.Where(part => !string.IsNullOrEmpty(part))) is { Length: > 0 } street ? street : null,
                City = address.Locality,
                StateOrProvince = address.Region,
                PostalCode = address.PostalCode,
                Country = address.Country,
            };

            if (address.HasType("home"))
            {
                builder.SetHomeAddress(postal);
                hasHomeAddress = true;
            }
            else
            {
                builder.SetBusinessAddress(postal);
                hasBusinessAddress = true;
            }
        }

        foreach (var url in card.Urls)
        {
            if (url.HasType("home"))
            {
                builder.Properties.SetValue(PropertyIds.PersonalHomePage, MapiPropertyType.Unicode, url.Value);
            }
            else
            {
                builder.BusinessHomePage ??= url.Value;
            }
        }

        if (card.Categories.Count > 0)
        {
            builder.Categories = [.. card.Categories];
        }

        return builder;

        static string GetNumber(VCardValue phone) => phone.GetTelephoneNumber() ?? phone.Value;
    }

    /// <summary>Adds the components of an item. The properties of the item are read as they are converted: when one is malformed, the components that are already added are removed.</summary>
    private static T AddItem<T>(VCalendar calendar, Func<T> add)
    {
        var count = calendar.Components.Count;
        var isAdded = false;
        try
        {
            var result = add();
            isAdded = true;
            return result;
        }
        finally
        {
            while (!isAdded && calendar.Components.Count > count)
            {
                calendar.Components.RemoveAt(calendar.Components.Count - 1);
            }
        }
    }

    public static VEvent AddAppointment(VCalendar calendar, MapiAppointment appointment) => AddItem(calendar, () => AddAppointmentCore(calendar, appointment));

    private static VEvent AddAppointmentCore(VCalendar calendar, MapiAppointment appointment)
    {
        var pattern = appointment.GetRecurrence();
        var series = pattern is not null && appointment.Start is { } start ? new Series(calendar, appointment, pattern, start) : null;
        var master = new VEvent
        {
            Uid = appointment.Uid ?? CreateUid(appointment),
            Sequence = appointment.Sequence,
            Stamp = CalendarDateTime.FromUtc(appointment.LastModificationTime ?? appointment.CreationTime ?? new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc)),
            Summary = appointment.Subject,
            Description = appointment.Body,
            Location = appointment.Location,
        };

        if (series is not null)
        {
            master.Start = series.Start;
            master.End = series.End;
        }
        else if (appointment.IsAllDay)
        {
            master.Start = appointment.Start is { } first ? CalendarDateTime.FromDate(GetDate(first)) : null;
            master.End = appointment.End is { } last ? CalendarDateTime.FromDate(GetDate(last)) : null;
        }
        else
        {
            master.Start = appointment.Start is { } first ? CalendarDateTime.FromUtc(first) : null;
            master.End = appointment.End is { } last ? CalendarDateTime.FromUtc(last) : null;
        }

        master.Transparency = GetTransparency(appointment.BusyStatus);
        if (appointment.Categories.Count > 0)
        {
            master.SetCategories(appointment.Categories);
        }

        if (appointment.SenderEmailAddress is { } organizer && appointment.IsMeeting)
        {
            master.Organizer = new CalendarAttendee(appointment.SenderSmtpAddress ?? organizer, appointment.SenderName);
        }

        foreach (var recipient in appointment.Recipients)
        {
            if (recipient.EmailAddress is { } address && recipient.RecipientType is MapiRecipientType.To or MapiRecipientType.Cc)
            {
                master.AddAttendee(new CalendarAttendee(recipient.SmtpAddress ?? address, recipient.DisplayName, recipient.RecipientType == MapiRecipientType.Cc ? "OPT-PARTICIPANT" : "REQ-PARTICIPANT"));
            }
        }

        if (appointment.ReminderSet && appointment.ReminderDelta is { } delta)
        {
            AddReminder(master, delta, appointment.Subject);
        }

        calendar.Add(master);
        if (pattern is null || series is null)
        {
            return master;
        }

        if (ToRule(pattern, series) is { } rule)
        {
            master.RecurrenceRule = rule;
        }

        var modified = pattern.Exceptions.Select(exception => exception.OriginalStartDate.Date).ToHashSet();
        foreach (var deleted in pattern.DeletedInstanceDates)
        {
            if (!modified.Contains(deleted.Date))
            {
                master.AddExceptionDate(series.GetOccurrence(deleted));
            }
        }

        // The event of an occurrence replaces it: it does not have the properties of the series ([RFC 5545] 3.8.4.4)
        var copied = master.Properties.Where(property => property.Name is "DESCRIPTION" or "CATEGORIES" or "ORGANIZER" or "ATTENDEE").ToList();
        if (copied.Sum(property => 64L + property.Value.Length) * pattern.Exceptions.Count > MaxCopiedLength)
        {
            copied.RemoveAll(property => property.Name is "DESCRIPTION" or "ATTENDEE");
        }

        foreach (var exception in pattern.Exceptions)
        {
            var isAllDay = exception.IsAllDay ?? appointment.IsAllDay;
            var occurrence = new VEvent
            {
                Uid = master.Uid,
                Sequence = master.Sequence,
                Stamp = master.Stamp,
                RecurrenceId = appointment.IsAllDay ? new CalendarDateTime(exception.OriginalStartDate, isDate: true) : series.ToCalendar(exception.OriginalStartDate),
                Summary = exception.Subject ?? appointment.Subject,
                Location = exception.Location ?? appointment.Location,
                Start = isAllDay ? new CalendarDateTime(exception.StartDateTime, isDate: true) : series.ToCalendar(exception.StartDateTime),
                End = isAllDay ? new CalendarDateTime(GetAllDayEnd(exception.StartDateTime, exception.EndDateTime - exception.StartDateTime), isDate: true) : series.ToCalendar(exception.EndDateTime),
                Transparency = GetTransparency(exception.BusyStatus ?? appointment.BusyStatus),
            };

            foreach (var property in copied)
            {
                var copy = new ContentLine(property.Name, property.Value);
                foreach (var parameter in property.Parameters)
                {
                    copy.Parameters.Add(parameter);
                }

                occurrence.Properties.Add(copy);
            }

            var reminder = exception.ReminderDelta is { } minutes ? TimeSpan.FromMinutes(minutes) : appointment.ReminderDelta;
            if ((exception.ReminderSet ?? (exception.ReminderDelta is not null || appointment.ReminderSet)) && reminder is { } value)
            {
                AddReminder(occurrence, value, occurrence.Summary);
            }

            calendar.Add(occurrence);
        }

        return master;
    }

    private static string GetTransparency(MapiBusyStatus status) => status == MapiBusyStatus.Free ? "TRANSPARENT" : "OPAQUE";

    private static void AddReminder(VEvent ev, TimeSpan delta, string? subject)
    {
        if (delta == TimeSpan.FromMinutes(DefaultReminderDelta))
        {
            delta = TimeSpan.FromMinutes(DefaultReminderMinutes);
        }

        var alarm = new CalendarComponent("VALARM");
        alarm.SetValue("ACTION", "DISPLAY");
        alarm.SetText("DESCRIPTION", subject ?? "Reminder");
        alarm.SetValue("TRIGGER", CalendarDuration.Format(-delta));
        ev.Components.Add(alarm);
    }

    /// <summary>Returns the date of a time in UTC at midnight in the time zone of its writer, such as the one of an all-day appointment: noon in UTC is in the same day for the offsets of less than 12 hours.</summary>
    private static DateOnly GetDate(DateTime value) => DateOnly.FromDateTime(AddClamped(value, TimeSpan.FromHours(12)));

    /// <summary>Returns the end of an event that lasts whole days, exclusive: at least the day after its start.</summary>
    private static DateTime GetAllDayEnd(DateTime start, TimeSpan duration) => AddClamped(start.Date, TimeSpan.FromDays(Math.Max(1, Math.Round(duration.TotalDays, MidpointRounding.AwayFromZero))));

    /// <summary>The times of a recurring appointment: the pattern has local times, in the time zone of the appointment.</summary>
    private sealed class Series
    {
        private readonly VCalendar _calendar;
        private readonly OutlookTimeZone _timeZone;
        private readonly DateTime _localStart;

        public Series(VCalendar calendar, MapiAppointment appointment, MapiRecurrencePattern pattern, DateTime start)
        {
            _calendar = calendar;
            IsAllDay = appointment.IsAllDay;

            // The pattern has a precision of a minute
            start = DateTime.SpecifyKind(start, DateTimeKind.Unspecified);
            _localStart = AddClamped(pattern.StartDate.Date, pattern.StartTimeOffset + new TimeSpan(start.Ticks % TimeSpan.TicksPerMinute));
            var difference = _localStart - start;
            if (difference.Duration() >= TimeSpan.FromDays(1) || start.Year > MaxYear)
            {
                // The start of the pattern is not the one of the appointment
                _localStart = IsAllDay ? GetDate(start).ToDateTime(TimeOnly.MinValue) : start;
                _timeZone = OutlookTimeZone.Fixed(TimeSpan.Zero, name: null);
            }
            else
            {
                _timeZone = OutlookTimeZone.Read(appointment) ?? OutlookTimeZone.Fixed(difference, name: null);
            }

            Start = GetOccurrence(_localStart);
            if (appointment.End is { } end)
            {
                end = DateTime.SpecifyKind(end, DateTimeKind.Unspecified);
                var localEnd = AddClamped(_localStart, end - start);
                if (IsAllDay)
                {
                    End = new CalendarDateTime(GetAllDayEnd(_localStart, end - start), isDate: true);
                }
                else if (!_timeZone.IsUtc && end.Year <= MaxYear && ToUtc(_localStart) == start && TimeZone.GetOffsetsAtUtc(end) is { } offsets)
                {
                    End = ToCalendar(AddClamped(end, offsets.Offset));
                }
                else
                {
                    End = ToCalendar(localEnd);
                }
            }
        }

        public bool IsAllDay { get; }

        public CalendarDateTime Start { get; }

        public CalendarDateTime? End { get; }

        /// <summary>Gets the time zone in the calendar, which is added when a time first needs it.</summary>
        private VTimeZone TimeZone => field ??= _timeZone.GetOrAdd(_calendar);

        /// <summary>Returns the start of the occurrence of a day.</summary>
        public CalendarDateTime GetOccurrence(DateTime date) => IsAllDay ? new CalendarDateTime(date, isDate: true) : ToCalendar(AddClamped(date.Date, _localStart.TimeOfDay));

        /// <summary>Returns the end of a rule whose last occurrence is on a day: it has the type of the start, and is in UTC for a time ([RFC 5545] 3.3.10).</summary>
        public CalendarDateTime GetUntil(DateTime date) => IsAllDay ? new CalendarDateTime(date, isDate: true) : CalendarDateTime.FromUtc(ToUtc(AddClamped(date.Date, _localStart.TimeOfDay)));

        /// <summary>Returns a local time in the time zone of the appointment.</summary>
        public CalendarDateTime ToCalendar(DateTime value) => _timeZone.IsUtc ? CalendarDateTime.FromUtc(DateTime.SpecifyKind(value, DateTimeKind.Utc)) : new CalendarDateTime(DateTime.SpecifyKind(value, DateTimeKind.Unspecified), TimeZone.Id);

        private DateTime ToUtc(DateTime value) => _timeZone.IsUtc ? value : AddClamped(value, -(TimeZone.GetUtcOffset(value) ?? TimeSpan.Zero));
    }

    public static MapiAppointmentBuilder ToAppointment(VEvent ev) => ToAppointment(ev, new MapiAppointmentBuilder());

    /// <summary>Adds a duration to a time, clamped to the range of <see cref="DateTime"/>: a duration can be as long as the text says.</summary>
    private static DateTime AddClamped(DateTime value, TimeSpan duration)
    {
        if (duration.Ticks > DateTime.MaxValue.Ticks - value.Ticks)
        {
            return DateTime.MaxValue;
        }

        if (duration.Ticks < -value.Ticks)
        {
            return DateTime.MinValue;
        }

        return value + duration;
    }

    private static T ToAppointment<T>(VEvent ev, T builder)
        where T : MapiAppointmentBuilder
    {
        builder.Subject = ev.Summary;
        builder.Body = ev.Description;
        builder.Location = ev.Location;
        builder.IsAllDay = ev.IsAllDay;
        builder.BusyStatus = GetBusyStatus(ev);
        builder.Uid = ev.Uid;
        builder.Sequence = ev.Sequence;
        if (ev.Organizer is not null || ev.Attendees.Count > 0)
        {
            builder.IsMeeting = true;
        }

        var (start, end) = GetUtcTimes(ev);
        builder.Start = start;
        builder.End = end;
        if (ev.Categories.Count > 0)
        {
            builder.Categories = ev.Categories;
        }

        if (ev.Organizer is { } organizer)
        {
            builder.SenderName = organizer.Name;
            builder.SenderEmailAddress = organizer.Address;
            builder.SenderAddressType = "SMTP";
        }

        foreach (var attendee in ev.Attendees)
        {
            builder.Recipients.Add(new MapiRecipientBuilder(attendee.Name, attendee.Address, string.Equals(attendee.Role, "OPT-PARTICIPANT", StringComparison.OrdinalIgnoreCase) ? MapiRecipientType.Cc : MapiRecipientType.To));
        }

        if (GetReminder(ev, start, end) is { } reminder)
        {
            builder.Reminder = reminder;
        }

        if (ev.Start is { } first && ev.RecurrenceRule is { } rule && start is { } firstUtc && end is { } lastUtc)
        {
            // The times that are not in a time zone of the calendar are stored as they are in UTC
            var timeZone = first.IsDate || first.ToUtc(ev.Calendar) is null ? null : ev.FindTimeZone(first);
            // The occurrences of an event with a duration have this duration, whose days are nominal: the first occurrence is shorter
            // or longer in UTC when the offset changes during it. The ones of an event with an end last the time between its start
            // and its end ([RFC 5545] 3.8.5.3).
            var duration = ev.End is null ? AddClamped(firstUtc, GetNominalDuration(ev)) - firstUtc : lastUtc - firstUtc;
            if (ToPattern(rule, first, duration, ev, timeZone, builder) is { } pattern)
            {
                var outlookTimeZone = (timeZone is null ? null : OutlookTimeZone.FromVTimeZone(timeZone, first.Value)) ?? OutlookTimeZone.Fixed(TimeSpan.Zero, "UTC");
                builder.Recurrence = pattern;
                builder.Properties.SetValue(NamedProperties.TimeZoneStruct, outlookTimeZone.ToStruct());
                builder.Properties.SetValue(NamedProperties.TimeZoneDescription, outlookTimeZone.Name);
            }
        }

        return builder;
    }

    private static MapiBusyStatus GetBusyStatus(VEvent ev) => string.Equals(ev.Transparency, "TRANSPARENT", StringComparison.OrdinalIgnoreCase) ? MapiBusyStatus.Free : MapiBusyStatus.Busy;

    /// <summary>Returns the times of an event in UTC. The floating times and the times in a time zone the calendar does not define are kept as they are.</summary>
    private static (DateTime? Start, DateTime? End) GetUtcTimes(VEvent ev)
    {
        if (ev.Start is not { } start)
        {
            return (null, ev.End is { } value ? ToUtc(value, ev.Calendar) : null);
        }

        var startUtc = ToUtc(start, ev.Calendar);
        if (ev.End is { } end)
        {
            return (startUtc, ToUtc(end, ev.Calendar));
        }

        // The days of a duration are nominal: they are added to the local time. The time is exact ([RFC 5545] 3.3.6).
        if (!start.IsDate && !start.IsUtc && start.ToUtc(ev.Calendar) is not null && CalendarDuration.ParseParts(ev.GetProperty("DURATION")?.Value) is { } duration && duration.Days != TimeSpan.Zero)
        {
            return (startUtc, AddClamped(ToUtc(new CalendarDateTime(AddClamped(start.Value, duration.Days), start.TimeZoneId), ev.Calendar), duration.Time));
        }

        return (startUtc, AddClamped(startUtc, GetNominalDuration(ev)));
    }

    /// <summary>Returns the duration of an event without an end, with days of 24 hours. The default is one day for a date, and no time otherwise ([RFC 5545] 3.6.1).</summary>
    private static TimeSpan GetNominalDuration(VEvent ev) => ev.Duration ?? (ev.IsAllDay ? TimeSpan.FromDays(1) : TimeSpan.Zero);

    private static DateTime ToUtc(CalendarDateTime value, VCalendar? calendar) => DateTime.SpecifyKind(value.ToUtc(calendar) ?? value.Value, DateTimeKind.Utc);

    /// <summary>Returns how long before the start the first alarm fires, or <see langword="null"/> when no alarm fires before the start.</summary>
    private static TimeSpan? GetReminder(VEvent ev, DateTime? start, DateTime? end)
    {
        var duration = end > start ? end.Value - start.Value : TimeSpan.Zero;
        foreach (var alarm in ev.Components.Where(component => component.Name == "VALARM"))
        {
            if (alarm.GetProperty("TRIGGER") is not { } property)
            {
                continue;
            }

            if (CalendarDuration.Parse(property.Value) is not { } trigger)
            {
                // The reminder of Outlook is relative to the start: an alarm at a given time is the time between both ([MS-OXCICAL] 2.1.3.1.1.20.62)
                if (CalendarDateTime.Parse(property) is { IsDate: false } time && time.ToUtc(ev.Calendar) is { } alarmTime && alarmTime <= start)
                {
                    return start.Value - alarmTime;
                }

                continue;
            }

            // The alarm of an event of 2 hours that fires 15 minutes before its end fires after its start
            var offset = string.Equals(property.GetParameter("RELATED"), "END", StringComparison.OrdinalIgnoreCase) ? duration : TimeSpan.Zero;
            if (trigger <= -offset)
            {
                return -(trigger + offset);
            }
        }

        return null;
    }

    /// <summary>Converts a meeting message to an invitation of iTIP (RFC 5546): a calendar with a <c>METHOD</c>.</summary>
    public static VEvent AddMeetingMessage(VCalendar calendar, MapiMeetingMessage message)
    {
        var master = AddItem(calendar, () => AddMeetingMessageCore(calendar, message));
        calendar.Method = message.MeetingMessageType switch
        {
            MapiMeetingMessageType.Request => "REQUEST",
            MapiMeetingMessageType.Cancellation => "CANCEL",
            _ => "REPLY",
        };

        return master;
    }

    private static VEvent AddMeetingMessageCore(VCalendar calendar, MapiMeetingMessage message)
    {
        var master = AddAppointmentCore(calendar, message);
        var events = calendar.Events.Where(ev => string.Equals(ev.Uid, master.Uid, StringComparison.Ordinal)).ToList();
        if (message.SenderEmailAddress is { } sender)
        {
            foreach (var ev in events)
            {
                ev.Organizer = new CalendarAttendee(message.SenderSmtpAddress ?? sender, message.SenderName);
            }
        }

        switch (message.MeetingMessageType)
        {
            case MapiMeetingMessageType.Request:
                foreach (var ev in events)
                {
                    ev.Status = "CONFIRMED";
                }

                break;
            case MapiMeetingMessageType.Cancellation:
                foreach (var ev in events)
                {
                    ev.Status = "CANCELLED";
                }

                break;
            default:
                // A response is sent by an attendee to the organizer, its recipient (RFC 5546 3.2.3)
                var organizer = message.Recipients.FirstOrDefault(recipient => recipient.RecipientType == MapiRecipientType.To && recipient.EmailAddress is not null);
                var status = message.MeetingMessageType switch
                {
                    MapiMeetingMessageType.Accepted => "ACCEPTED",
                    MapiMeetingMessageType.Tentative => "TENTATIVE",
                    _ => "DECLINED",
                };

                foreach (var ev in events)
                {
                    ev.RemoveProperties("ORGANIZER");
                    ev.RemoveProperties("ATTENDEE");
                    if (organizer is not null)
                    {
                        ev.Organizer = new CalendarAttendee(organizer.SmtpAddress ?? organizer.EmailAddress!, organizer.DisplayName);
                    }

                    if (message.SenderEmailAddress is { } attendee)
                    {
                        ev.AddAttendee(new CalendarAttendee(message.SenderSmtpAddress ?? attendee, message.SenderName, ParticipationStatus: status));
                    }
                }

                break;
        }

        return master;
    }

    /// <summary>Converts an invitation of iTIP to a meeting message, or returns <see langword="null"/> when the calendar is not an invitation, a cancellation or a response.</summary>
    public static MapiMeetingMessageBuilder? ToMeetingMessage(VCalendar calendar)
    {
        if ((calendar.Events.FirstOrDefault(ev => ev.RecurrenceId is null) ?? calendar.Events.FirstOrDefault()) is not { } ev)
        {
            return null;
        }

        MapiMeetingMessageType? type = calendar.Method?.Trim().ToUpperInvariant() switch
        {
            "REQUEST" => MapiMeetingMessageType.Request,
            "CANCEL" => MapiMeetingMessageType.Cancellation,
            "REPLY" => (ev.Attendees is [var first, ..] ? first.ParticipationStatus : null)?.Trim().ToUpperInvariant() switch
            {
                "ACCEPTED" => MapiMeetingMessageType.Accepted,
                "TENTATIVE" => MapiMeetingMessageType.Tentative,
                "DECLINED" => MapiMeetingMessageType.Declined,
                _ => null,
            },
            _ => null,
        };

        if (type is not { } meetingMessageType)
        {
            return null;
        }

        var builder = ToAppointment(ev, new MapiMeetingMessageBuilder(meetingMessageType));
        if (meetingMessageType == MapiMeetingMessageType.Cancellation)
        {
            builder.BusyStatus = MapiBusyStatus.Free;
        }

        if (meetingMessageType is not (MapiMeetingMessageType.Request or MapiMeetingMessageType.Cancellation))
        {
            // The attendee who responds is the sender, and the organizer the recipient
            var attendee = ev.Attendees[0];
            builder.SenderName = attendee.Name;
            builder.SenderEmailAddress = attendee.Address;
            builder.SenderAddressType = "SMTP";
            builder.Recipients.Clear();
            if (ev.Organizer is { } organizer)
            {
                builder.Recipients.Add(new MapiRecipientBuilder(organizer.Name, organizer.Address, MapiRecipientType.To));
            }
        }

        return builder;
    }

    public static VTodo AddTask(VCalendar calendar, MapiTask task) => AddItem(calendar, () => AddTaskCore(calendar, task));

    private static VTodo AddTaskCore(VCalendar calendar, MapiTask task)
    {
        var todo = calendar.Add(new VTodo());
        todo.Uid = CreateUid(task);
        todo.SetDateTime("DTSTAMP", CalendarDateTime.FromUtc(task.LastModificationTime ?? task.CreationTime ?? new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc)));
        todo.Summary = task.Subject;
        todo.Description = task.Body;
        todo.Start = task.StartDate is { } start ? CalendarDateTime.FromDate(GetDate(start)) : null;
        todo.Due = task.DueDate is { } due ? CalendarDateTime.FromDate(GetDate(due)) : null;
        todo.Completed = task.DateCompleted is { } completed ? CalendarDateTime.FromUtc(DateTime.SpecifyKind(completed, DateTimeKind.Utc)) : null;
        todo.PercentComplete = (int)Math.Round(Math.Clamp(task.PercentComplete, 0, 1) * 100, MidpointRounding.AwayFromZero);
        todo.Status = task.Status switch
        {
            MapiTaskStatus.InProgress => "IN-PROCESS",
            MapiTaskStatus.Complete => "COMPLETED",
            _ => "NEEDS-ACTION",
        };

        todo.Priority = task.Importance switch { MapiImportance.High => 1, MapiImportance.Low => 9, _ => 5 };
        return todo;
    }

    public static MapiTaskBuilder ToTask(VTodo todo)
    {
        // The start and the due date of a task are dates, stored as midnight in UTC: the time of the to-do, whatever its time zone is, is in this day for its writer
        var builder = new MapiTaskBuilder
        {
            Subject = todo.Summary,
            Body = todo.Description,
            StartDate = todo.Start is { } start ? DateTime.SpecifyKind(start.Value.Date, DateTimeKind.Utc) : null,
            DueDate = todo.Due is { } due ? DateTime.SpecifyKind(due.Value.Date, DateTimeKind.Utc) : null,
            DateCompleted = todo.Completed is { } completed ? ToUtc(completed, todo.Calendar) : null,
            PercentComplete = Math.Clamp(todo.PercentComplete ?? 0, 0, 100) / 100.0,
            Status = todo.Status?.ToUpperInvariant() switch
            {
                "IN-PROCESS" => MapiTaskStatus.InProgress,
                "COMPLETED" => MapiTaskStatus.Complete,
                _ => MapiTaskStatus.NotStarted,
            },
            Importance = todo.Priority switch { >= 1 and <= 4 => MapiImportance.High, >= 6 and <= 9 => MapiImportance.Low, _ => MapiImportance.Normal },
        };

        return builder;
    }

    /// <summary>Returns the rule of a pattern, or <see langword="null"/> for a pattern of the Hijri calendar, or for the nth day of a pattern without days.</summary>
    private static RecurrenceRule? ToRule(MapiRecurrencePattern pattern, Series series)
    {
        var yearly = pattern.Frequency == MapiRecurrenceFrequency.Yearly;
        string rule;
        switch (pattern.PatternType)
        {
            case MapiRecurrencePatternType.Day:
                rule = Format($"FREQ=DAILY;INTERVAL={Math.Max(1, pattern.Period / 1440)}");
                break;
            case MapiRecurrencePatternType.Week:
                rule = Format($"FREQ=WEEKLY;INTERVAL={Math.Max(1, pattern.Period)}") + FormatDays(pattern.DaysOfWeek);
                break;
            case MapiRecurrencePatternType.Month or MapiRecurrencePatternType.MonthEnd or MapiRecurrencePatternType.MonthNth:
                rule = yearly
                    ? Format($"FREQ=YEARLY;INTERVAL={Math.Max(1, pattern.Period / 12)};BYMONTH={pattern.StartDate.Month}")
                    : Format($"FREQ=MONTHLY;INTERVAL={Math.Max(1, pattern.Period)}");
                if (pattern.PatternType == MapiRecurrencePatternType.MonthNth)
                {
                    var days = FormatDays(pattern.DaysOfWeek);
                    if (days.Length == 0)
                    {
                        return null;
                    }

                    rule += days + Format($";BYSETPOS={(pattern.WeekOfMonth >= 5 ? -1 : Math.Max(1, pattern.WeekOfMonth))}");
                }
                else
                {
                    // The day 31 is the last day of the shorter months, which a rule skips ([MS-OXCICAL] 2.1.3.2.2.3)
                    rule += Format($";BYMONTHDAY={(pattern.PatternType == MapiRecurrencePatternType.MonthEnd || pattern.DayOfMonth >= 31 ? -1 : Math.Max(1, pattern.DayOfMonth))}");
                }

                break;
            default:
                return null;
        }

        rule += ";WKST=" + new ByDay(pattern.FirstDayOfWeek);
        switch (pattern.EndType)
        {
            case MapiRecurrenceEndType.EndAfterOccurrences:
                rule += Format($";COUNT={Math.Max(1, pattern.OccurrenceCount)}");
                break;
            case MapiRecurrenceEndType.EndAfterDate when pattern.EndDate.Year <= MaxYear:
                rule += ";UNTIL=" + series.GetUntil(pattern.EndDate);
                break;
        }

        return RecurrenceRule.Parse(rule);

        static string Format(FormattableString value) => value.ToString(CultureInfo.InvariantCulture);

        static string FormatDays(MapiDaysOfWeek daysOfWeek)
        {
            var days = string.Join(',', GetDays(daysOfWeek).Select(day => new ByDay(day)));
            return days.Length == 0 ? "" : ";BYDAY=" + days;
        }
    }

    /// <summary>Returns the pattern of a rule, or <see langword="null"/> when Outlook cannot represent the rule.</summary>
    private static MapiRecurrencePattern? ToPattern(RecurrenceRule rule, CalendarDateTime eventStart, TimeSpan duration, VEvent ev, VTimeZone? timeZone, MapiAppointmentBuilder builder)
    {
        // [MS-OXOCAL] 2.2.1.44.1: the maximum intervals are 999 days, 99 weeks and 99 months, and the dates are from 1601 to 4500
        var start = eventStart.Value;
        var maxInterval = rule switch { DailyRecurrenceRule => 999, YearlyRecurrenceRule => 99 / 12, _ => 99 };
        IReadOnlyList<int> setPositions = rule.BySetPositions ?? [];
        if (rule.ByHours is not null || rule.ByMinutes is not null || rule.BySeconds is not null || setPositions.Count > 1 || rule.Interval > maxInterval || start < MapiRecurrencePattern.Origin || start.Year > MaxYear)
        {
            return null;
        }

        var pattern = new MapiRecurrencePattern
        {
            StartDate = start.Date,
            StartTimeOffset = start.TimeOfDay,
            EndTimeOffset = start.TimeOfDay + duration,
            FirstDayOfWeek = rule.WeekStart,
        };

        switch (rule)
        {
            case DailyRecurrenceRule daily when setPositions.Count == 0 && daily.ByWeekDays.Count == 0 && rule.ByMonths.Count == 0 && rule.ByMonthDays.Count == 0:
                pattern.Frequency = MapiRecurrenceFrequency.Daily;
                pattern.PatternType = MapiRecurrencePatternType.Day;
                pattern.Period = rule.Interval * 1440;
                pattern.FirstDateTime = (int)((long)(start.Date - MapiRecurrencePattern.Origin).TotalMinutes % pattern.Period);
                break;
            case WeeklyRecurrenceRule weekly when setPositions.Count == 0 && rule.ByMonths.Count == 0:
                pattern.Frequency = MapiRecurrenceFrequency.Weekly;
                pattern.PatternType = MapiRecurrencePatternType.Week;
                pattern.Period = rule.Interval;
                pattern.DaysOfWeek = ToDaysOfWeek(weekly.ByWeekDays is [] ? [start.DayOfWeek] : weekly.ByWeekDays);

                // The first week can start before the origin of the dates
                var weekStart = start.Date.AddDays(-(((int)start.DayOfWeek - (int)rule.WeekStart + 7) % 7));
                var period = pattern.Period * 10080L;
                pattern.FirstDateTime = (int)(((long)(weekStart - MapiRecurrencePattern.Origin).TotalMinutes + period) % period);
                break;
            case MonthlyRecurrenceRule or YearlyRecurrenceRule:
                {
                    var yearlyRule = rule as YearlyRecurrenceRule;
                    var yearly = yearlyRule is not null;
                    if (yearlyRule is { ByYearDays.Count: > 0 } or { ByWeekNumbers.Count: > 0 })
                    {
                        return null;
                    }

                    var days = (yearlyRule is null ? ((MonthlyRecurrenceRule)rule).ByWeekDays : yearlyRule.ByWeekDays) ?? [];
                    if (yearly && (rule.ByMonths.Count > 1 || (rule.ByMonths.Count == 1 && rule.ByMonths[0] != start.Month)))
                    {
                        return null;
                    }

                    if (!yearly && rule.ByMonths.Count > 0)
                    {
                        return null;
                    }

                    // [RFC 5545] 3.3.10: without BYMONTH, the days of a yearly rule are not in the month of the start. BYMONTHDAY is
                    // a day of each month, and BYDAY is the nth day of the year, which is in January, or in December for the last one
                    var hasDaysOfYear = yearly && rule.ByMonths.Count == 0;
                    if (hasDaysOfYear && rule.ByMonthDays.Count > 0)
                    {
                        return null;
                    }

                    pattern.Frequency = yearly ? MapiRecurrenceFrequency.Yearly : MapiRecurrenceFrequency.Monthly;
                    pattern.Period = yearly ? rule.Interval * 12 : rule.Interval;
                    if (days.Count > 0)
                    {
                        // The nth day: BYDAY=2MO, or BYDAY=MO,TU;BYSETPOS=2. BYDAY=1MO,1TU is two days of each month, while Outlook has only
                        // the first of its days
                        var positions = days.Select(day => day.Ordinal ?? 0).Distinct().ToList();
                        var position = positions is [0] && setPositions.Count == 1 ? setPositions[0] : positions is [var single] && single != 0 && setPositions.Count == 0 && days.Select(day => day.DayOfWeek).Distinct().Count() == 1 ? single : 0;
                        if (position is 0 or < -1 or > 4 || rule.ByMonthDays.Count > 0)
                        {
                            return null;
                        }

                        if (hasDaysOfYear && start.Month != (position == -1 ? 12 : 1))
                        {
                            return null;
                        }

                        pattern.PatternType = MapiRecurrencePatternType.MonthNth;
                        pattern.DaysOfWeek = ToDaysOfWeek(days.Select(day => day.DayOfWeek));
                        pattern.WeekOfMonth = position == -1 ? 5 : position;
                    }
                    else if (rule.ByMonthDays is [-1] && setPositions.Count == 0)
                    {
                        pattern.PatternType = MapiRecurrencePatternType.MonthEnd;
                        pattern.DayOfMonth = 31;
                    }
                    else if (rule.ByMonthDays.Count <= 1 && setPositions.Count == 0)
                    {
                        var day = rule.ByMonthDays.Count == 1 ? rule.ByMonthDays[0] : start.Day;
                        if (day < 1)
                        {
                            return null;
                        }

                        pattern.PatternType = MapiRecurrencePatternType.Month;
                        pattern.DayOfMonth = day;
                    }
                    else
                    {
                        return null;
                    }

                    var months = ((start.Year - 1601) * 12) + start.Month - 1;
                    pattern.FirstDateTime = (int)(MapiRecurrencePattern.Origin.AddMonths(months % pattern.Period) - MapiRecurrencePattern.Origin).TotalMinutes;
                    break;
                }

            default:
                return null;
        }

        return AddOccurrences(pattern, rule, eventStart, ev, timeZone, builder) ? pattern : null;
    }

    private static MapiDaysOfWeek ToDaysOfWeek(IEnumerable<DayOfWeek> days) => days.Aggregate(MapiDaysOfWeek.None, (current, day) => current | (MapiDaysOfWeek)(1 << (int)day));

    /// <summary>Adds the end of a rule to its pattern, and its deleted and modified occurrences, or returns <see langword="false"/> when the occurrences are not supported.</summary>
    private static bool AddOccurrences(MapiRecurrencePattern pattern, RecurrenceRule rule, CalendarDateTime start, VEvent ev, VTimeZone? timeZone, MapiAppointmentBuilder builder)
    {
        var deleted = new List<DateTime>();
        var exceptions = new List<MapiRecurrenceException>();
        var last = start.Value;
        var count = 0;
        var hasEnd = !rule.IsForever;
        try
        {
            // The dates that are not an occurrence of the rule are ignored ([MS-OXCICAL] 2.1.3.1.1.20.13)
            var excluded = ev.GetExcludedOccurrences().ToHashSet();
            var modified = ev.Calendar?.FindModifiedOccurrences(ev, start, timeZone) ?? ModifiedOccurrences.Empty;
            var lastChange = excluded.Append(modified.GetLast(start)).Max();
            foreach (var occurrence in ev.GetRuleOccurrences(start))
            {
                if (count == MaxOccurrences || occurrence.Year > MaxYear)
                {
                    hasEnd = false;
                    break;
                }

                if (!hasEnd && occurrence > lastChange)
                {
                    break;
                }

                count++;
                last = occurrence;
                if (modified.Find(occurrence, start) is { } replacement)
                {
                    deleted.Add(occurrence.Date);
                    if (!IsCancelled(replacement) && exceptions.Count < ushort.MaxValue)
                    {
                        exceptions.Add(ToException(replacement, occurrence, ev, timeZone, builder));
                    }
                }
                else if (excluded.Contains(occurrence))
                {
                    deleted.Add(occurrence.Date);
                }
            }
        }
        catch (NotSupportedException)
        {
            return false;
        }

        if (hasEnd)
        {
            pattern.EndType = rule.Occurrences is not null ? MapiRecurrenceEndType.EndAfterOccurrences : MapiRecurrenceEndType.EndAfterDate;
            pattern.OccurrenceCount = count;
            pattern.EndDate = last.Date;
        }

        foreach (var date in deleted)
        {
            pattern.DeletedInstanceDates.Add(date);
        }

        foreach (var exception in exceptions.OrderBy(exception => exception.StartDateTime))
        {
            pattern.ModifiedInstanceDates.Add(exception.StartDateTime.Date);
            pattern.Exceptions.Add(exception);
        }

        return true;
    }

    internal static bool IsCancelled(VEvent ev) => string.Equals(ev.Status, "CANCELLED", StringComparison.OrdinalIgnoreCase);

    /// <summary>Converts an event that replaces an occurrence: its times in the time zone of the series, and its values that differ from the ones of the series.</summary>
    private static MapiRecurrenceException ToException(VEvent occurrence, DateTime original, VEvent series, VTimeZone? timeZone, MapiAppointmentBuilder builder)
    {
        var (startUtc, endUtc) = GetUtcTimes(occurrence);
        var start = startUtc ?? original;
        var end = endUtc ?? start;
        end = end > start ? end : start;
        var isAllDay = occurrence.IsAllDay;
        var localStart = ToLocal(start);

        // The offset can change during the occurrence. The end has the time after the start in a time that is repeated.
        var localEnd = ToLocal(end);
        if (localEnd < localStart)
        {
            localEnd = AddClamped(localStart, end - start);
        }

        var exception = new MapiRecurrenceException
        {
            OriginalStartDate = DateTime.SpecifyKind(original, DateTimeKind.Unspecified),
            StartDateTime = DateTime.SpecifyKind(localStart, DateTimeKind.Unspecified),
            EndDateTime = DateTime.SpecifyKind(localEnd, DateTimeKind.Unspecified),
            Subject = occurrence.Summary == series.Summary ? null : occurrence.Summary,
            Location = occurrence.Location == series.Location ? null : occurrence.Location,
            IsAllDay = isAllDay == series.IsAllDay ? null : isAllDay,
        };

        var busyStatus = GetBusyStatus(occurrence);
        if (busyStatus != builder.BusyStatus)
        {
            exception.BusyStatus = busyStatus;
        }

        var reminder = GetReminder(occurrence, startUtc, endUtc);
        if (reminder is not null != builder.Reminder is not null)
        {
            exception.ReminderSet = reminder is not null;
        }

        if (reminder is { } value && value != builder.Reminder)
        {
            exception.ReminderDelta = (int)value.TotalMinutes;
        }

        return exception;

        DateTime ToLocal(DateTime value) => !isAllDay && timeZone?.GetOffsetsAtUtc(value) is { } offsets ? AddClamped(value, offsets.Offset) : value;
    }

    private static IEnumerable<DayOfWeek> GetDays(MapiDaysOfWeek days)
    {
        for (var day = DayOfWeek.Sunday; day <= DayOfWeek.Saturday; day++)
        {
            if (((int)days & (1 << (int)day)) != 0)
            {
                yield return day;
            }
        }
    }

    private static void AddPhone(VCard card, string? number, params string[] types)
    {
        if (!string.IsNullOrEmpty(number))
        {
            card.Phones.Add(new VCardValue(number, types));
        }
    }

    private static void AddAddress(VCard card, MapiPostalAddress address, string type)
    {
        if (address.IsEmpty)
        {
            return;
        }

        var result = new VCardAddress { Street = address.Street, Locality = address.City, Region = address.StateOrProvince, PostalCode = address.PostalCode, Country = address.Country };
        result.Types.Add(type);
        card.Addresses.Add(result);
    }

    /// <summary>Returns a unique identifier derived from the item, so that the same item converts to the same identifier.</summary>
    private static string CreateUid(MapiMessage item)
    {
        var key = string.Join("|", item.InternetMessageId, item.Subject, item.CreationTime?.Ticks, item.NodeId, item.MessageClass);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..32] + "@meziantou.framework.email";
    }
}
