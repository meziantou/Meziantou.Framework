using System.Text;
using Meziantou.Framework.Email.Internals;

namespace Meziantou.Framework.Email.Calendar;

/// <summary>An iCalendar object ([RFC 5545], <c>.ics</c>): its events, to-dos, time zones and the other components.</summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../../tests/Meziantou.Framework.Email.Tests/CalendarTests.cs" ref:region="VCalendar_Usage" ref:dedent="true">
/// var calendar = VCalendar.Load(path).Single();
/// var meeting = calendar.Events.First();
/// Assert.Equal("Weekly meeting", meeting.Summary);
/// Assert.Equal("Room 1; building A", meeting.Location);
///
/// // The start is 9:00 in Paris: the time zone of the calendar converts it to UTC
/// Assert.Equal(new DateTime(2026, 1, 5, 8, 0, 0, DateTimeKind.Utc), meeting.Start!.Value.ToUtc(calendar));
/// Assert.Equal(new DateTime(2026, 1, 5, 9, 0, 0), meeting.GetOccurrences().First());
///
/// var created = new VCalendar();
/// var ev = created.Add(new VEvent
/// {
///     Uid = "launch@example.com",
///     Summary = "Launch",
///     Start = CalendarDateTime.FromUtc(new DateTime(2026, 6, 1, 14, 0, 0, DateTimeKind.Utc)),
///     Duration = TimeSpan.FromHours(1),
///     RecurrenceRule = RecurrenceRule.Parse("FREQ=WEEKLY;COUNT=4"),
/// });
/// var text = created.ToString();
/// </code>
/// </example>
public sealed class VCalendar : CalendarComponent
{
    private const long MaxSize = 64 * 1024 * 1024;
    private const int MaxDepth = 32;
    private const int MaxCachedOccurrences = 1_000_000;

    private readonly ComponentIndex<VTimeZone> _timeZones;
    private readonly ComponentIndex<VEvent> _modifiedOccurrences;
    private readonly Lock _seriesLock = new();
    private readonly Dictionary<(string Uid, bool IsDate, bool IsUtc, string? TimeZoneId, VTimeZone? TimeZone), ModifiedOccurrences> _seriesOccurrences = [];
    private (int Events, int TimeZones) _seriesVersion;
    private int _seriesOccurrenceCount;

    /// <summary>Creates a calendar with the properties <c>VERSION:2.0</c> and <c>PRODID</c>.</summary>
    public VCalendar()
        : this(addDefaults: true)
    {
    }

    internal VCalendar(bool addDefaults)
        : base("VCALENDAR")
    {
        Calendar = this;
        _timeZones = new(ComponentList, ["TZID"], timeZone => timeZone.Id);
        _modifiedOccurrences = new(ComponentList, ["UID", "RECURRENCE-ID", "DTSTART", "SEQUENCE", "STATUS"], ev => ev.RecurrenceId is null ? null : ev.Uid);
        if (addDefaults)
        {
            Properties.Add(new ContentLine("VERSION", "2.0"));
            Properties.Add(new ContentLine("PRODID", "-//Meziantou//Meziantou.Framework.Email//EN"));
        }
    }

    /// <summary>Gets or sets the identifier of the product that wrote the calendar (<c>PRODID</c>).</summary>
    public string? ProductId
    {
        get => GetText("PRODID");
        set => SetText("PRODID", value);
    }

    /// <summary>Gets or sets the method of an iTIP message (<c>METHOD</c>), such as <c>REQUEST</c>.</summary>
    public string? Method
    {
        get => GetProperty("METHOD")?.Value;
        set => SetValue("METHOD", value);
    }

    /// <summary>Gets the events.</summary>
    public IEnumerable<VEvent> Events => GetComponents<VEvent>();

    /// <summary>Gets the to-dos.</summary>
    public IEnumerable<VTodo> Todos => GetComponents<VTodo>();

    /// <summary>Gets the time zones.</summary>
    public IEnumerable<VTimeZone> TimeZones => GetComponents<VTimeZone>();

    /// <summary>Returns the definition of a time zone.</summary>
    /// <param name="id">The identifier of the time zone (<c>TZID</c>).</param>
    /// <returns>The time zone, or <see langword="null"/> when the calendar does not define it.</returns>
    public VTimeZone? FindTimeZone(string id) => _timeZones.FindFirst(id);

    /// <summary>Returns the events that replace an occurrence of a recurring event: the ones with its <c>UID</c> and a <c>RECURRENCE-ID</c>.</summary>
    /// <param name="ev">The recurring event.</param>
    /// <param name="start">The start of <paramref name="ev"/>.</param>
    /// <param name="timeZone">The time zone of <paramref name="start"/>, or <see langword="null"/>.</param>
    internal ModifiedOccurrences FindModifiedOccurrences(VEvent ev, CalendarDateTime start, VTimeZone? timeZone)
    {
        if (ev.Uid is not { } uid || ev.RecurrenceId is not null || _modifiedOccurrences.FindFirst(uid) is null)
        {
            return ModifiedOccurrences.Empty;
        }

        // The other events with the same UID have the same occurrences: they are read once
        if (_modifiedOccurrences.GetVersion() is not { } eventsVersion || _timeZones.GetVersion() is not { } timeZonesVersion)
        {
            return ModifiedOccurrences.Create(_modifiedOccurrences.Find(uid), ev, start, timeZone);
        }

        var version = (eventsVersion, timeZonesVersion);
        var key = (uid, start.IsDate, start.IsUtc, timeZone is null ? null : start.TimeZoneId, timeZone);
        lock (_seriesLock)
        {
            if (_seriesVersion == version && _seriesOccurrences.TryGetValue(key, out var cached) && cached.IsCurrent)
            {
                return cached;
            }
        }

        var result = ModifiedOccurrences.Create(_modifiedOccurrences.Find(uid), ev, start, timeZone);
        lock (_seriesLock)
        {
            if (_seriesVersion != version || _seriesOccurrenceCount > MaxCachedOccurrences)
            {
                _seriesOccurrences.Clear();
                _seriesOccurrenceCount = 0;
                _seriesVersion = version;
            }

            _seriesOccurrences[key] = result;
            _seriesOccurrenceCount += result.Count;
        }

        return result;
    }

    /// <summary>Adds a component, such as an event.</summary>
    /// <typeparam name="T">The type of the component.</typeparam>
    /// <param name="component">The component.</param>
    /// <returns>The component.</returns>
    public T Add<T>(T component)
        where T : CalendarComponent
    {
        ArgumentNullException.ThrowIfNull(component);
        Components.Add(component);
        SetCalendar(component, this);
        return component;
    }

    /// <summary>Adds an appointment of Outlook: an event, with its recurrence rule, the dates of its deleted occurrences (<c>EXDATE</c>), and an event per modified occurrence (<c>RECURRENCE-ID</c>). The times are in UTC, except the ones of a recurring appointment: they are in its time zone, whose definition (<c>VTIMEZONE</c>) is added to the calendar.</summary>
    /// <param name="appointment">The appointment.</param>
    /// <returns>The event of the appointment.</returns>
    /// <exception cref="InvalidEmailDataException">The recurrence of the appointment is malformed. The calendar is not modified.</exception>
    public VEvent AddAppointment(MapiAppointment appointment)
    {
        ArgumentNullException.ThrowIfNull(appointment);
        return CalendarConverter.AddAppointment(this, appointment);
    }

    /// <summary>
    /// Adds a meeting message of Outlook, and sets the method of the calendar, so that it is an invitation of iTIP (RFC 5546):
    /// an invitation is <c>METHOD:REQUEST</c>, a cancellation <c>METHOD:CANCEL</c> with the status <c>CANCELLED</c>, and a
    /// response <c>METHOD:REPLY</c>, whose attendee is the sender with the participation status of the response, and whose
    /// organizer is the recipient.
    /// </summary>
    /// <param name="message">The meeting message.</param>
    /// <returns>The event of the meeting.</returns>
    /// <exception cref="InvalidEmailDataException">The recurrence of the meeting is malformed. The calendar is not modified.</exception>
    /// <example>
    /// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../../tests/Meziantou.Framework.Email.Tests/CalendarTests.cs" ref:region="MapiMeetingMessageBuilder_Usage" ref:dedent="true">
    /// var invitation = VCalendar.Parse("""
    ///     BEGIN:VCALENDAR
    ///     VERSION:2.0
    ///     PRODID:-//Example//Example//EN
    ///     METHOD:REQUEST
    ///     BEGIN:VEVENT
    ///     UID:meeting-42@example.com
    ///     SEQUENCE:1
    ///     DTSTAMP:20260301T080000Z
    ///     DTSTART:20260302T090000Z
    ///     DTEND:20260302T100000Z
    ///     SUMMARY:Project review
    ///     LOCATION:Room 1
    ///     ORGANIZER;CN=Alice:mailto:alice@example.com
    ///     ATTENDEE;CN=Bob;ROLE=REQ-PARTICIPANT:mailto:bob@example.com
    ///     END:VEVENT
    ///     END:VCALENDAR
    ///     """)[0];
    ///
    /// // The invitation as a meeting request of Outlook
    /// var request = Assert.IsType&lt;MapiMeetingMessage&gt;(MsgFile.Load(MsgFile.ToByteArray(invitation.ToMapiMeetingMessageBuilder())));
    /// Assert.Equal(MapiMeetingMessageType.Request, request.MeetingMessageType);
    /// Assert.Equal("IPM.Schedule.Meeting.Request", request.MessageClass);
    /// Assert.Equal("meeting-42@example.com", request.Uid);
    /// Assert.Equal("alice@example.com", request.SenderEmailAddress);
    /// Assert.Equal("bob@example.com", request.Recipients.Single().EmailAddress);
    ///
    /// // And back as an invitation
    /// var calendar = new VCalendar();
    /// var meeting = calendar.AddMeetingMessage(request);
    /// Assert.Equal("REQUEST", calendar.Method);
    /// Assert.Equal("meeting-42@example.com", meeting.Uid);
    /// Assert.Equal(1, meeting.Sequence);
    /// </code>
    /// </example>
    public VEvent AddMeetingMessage(MapiMeetingMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        return Internals.CalendarConverter.AddMeetingMessage(this, message);
    }

    /// <summary>Converts the calendar, an invitation of iTIP (RFC 5546), to a meeting message of Outlook: <c>METHOD:REQUEST</c> to an invitation, <c>METHOD:CANCEL</c> to a cancellation, and <c>METHOD:REPLY</c> to the response its attendee gives (<c>PARTSTAT</c>).</summary>
    /// <returns>The builder of the meeting message, from the first event of the calendar and the events of its modified occurrences.</returns>
    /// <exception cref="InvalidOperationException">The calendar has no event, or its method is not the one of a meeting message.</exception>
    /// <exception cref="NotSupportedException">The definition of a time zone has a recurrence rule that is not supported, as <see cref="VTimeZone.GetUtcOffset"/> describes.</exception>
    public MapiMeetingMessageBuilder ToMapiMeetingMessageBuilder()
    {
        return Internals.CalendarConverter.ToMeetingMessage(this) ?? throw new InvalidOperationException("The calendar is not an invitation, a cancellation or a response: it needs an event and the method REQUEST, CANCEL, or REPLY with the participation status of its attendee.");
    }

    /// <summary>Adds a task of Outlook as a to-do.</summary>
    /// <param name="task">The task.</param>
    /// <returns>The to-do.</returns>
    public VTodo AddTask(MapiTask task)
    {
        ArgumentNullException.ThrowIfNull(task);
        return CalendarConverter.AddTask(this, task);
    }

    /// <summary>Reads the calendars of a text (a file usually has one).</summary>
    /// <param name="text">The text.</param>
    /// <returns>The calendars.</returns>
    /// <exception cref="InvalidEmailDataException">The components are nested deeper than 32 levels.</exception>
    public static IReadOnlyList<VCalendar> Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var result = new List<VCalendar>();
        var stack = new Stack<CalendarComponent>();
        foreach (var line in ContentLineReader.Parse(text))
        {
            if (line.Name == "BEGIN")
            {
                var name = GetComponentName(line);
                if (name.Length == 0)
                {
                    continue;
                }

                if (stack.Count >= MaxDepth)
                {
                    throw new InvalidEmailDataException("The components of the iCalendar object are nested too deeply.");
                }

                var component = CalendarComponent.Create(name);
                if (stack.Count == 0)
                {
                    if (component is not VCalendar)
                    {
                        // A component outside a calendar is ignored, with its content
                        stack.Push(component);
                        continue;
                    }
                }
                else
                {
                    stack.Peek().Components.Add(component);
                }

                stack.Push(component);
                continue;
            }

            if (line.Name == "END")
            {
                var name = GetComponentName(line);
                if (stack.Count > 0 && string.Equals(stack.Peek().Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    var component = stack.Pop();
                    if (stack.Count == 0 && component is VCalendar calendar)
                    {
                        SetCalendar(calendar, calendar);
                        result.Add(calendar);
                    }
                }

                continue;
            }

            if (stack.Count > 0)
            {
                stack.Peek().Properties.Add(line);
            }
        }

        // A calendar without its END line is kept
        if (stack.Count > 0 && stack.Last() is VCalendar unclosed)
        {
            SetCalendar(unclosed, unclosed);
            result.Add(unclosed);
        }

        return result;
    }

    /// <summary>Reads the calendars of a file, in UTF-8 (or Latin-1 when the bytes are not UTF-8).</summary>
    /// <param name="data">The content of the file.</param>
    /// <returns>The calendars.</returns>
    /// <exception cref="InvalidEmailDataException">The components are nested deeper than 32 levels.</exception>
    public static IReadOnlyList<VCalendar> Load(ReadOnlySpan<byte> data) => Parse(ContentLineReader.DecodeFile(data));

    /// <summary>Reads the calendars of a stream, until its end.</summary>
    /// <param name="stream">The stream.</param>
    /// <returns>The calendars.</returns>
    /// <exception cref="InvalidEmailDataException">The components are nested deeper than 32 levels.</exception>
    /// <exception cref="EmailResourceLimitException">The content is larger than 64 MB.</exception>
    public static IReadOnlyList<VCalendar> Load(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return Load(StreamHelper.ReadAll(stream, MaxSize));
    }

    /// <summary>Reads the calendars of an <c>.ics</c> file.</summary>
    /// <param name="path">The path of the file.</param>
    /// <returns>The calendars.</returns>
    /// <exception cref="InvalidEmailDataException">The components are nested deeper than 32 levels.</exception>
    /// <exception cref="EmailResourceLimitException">The content is larger than 64 MB.</exception>
    public static IReadOnlyList<VCalendar> Load(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        using var stream = File.OpenRead(path);
        return Load(stream);
    }

    /// <summary>Writes the calendar in an <c>.ics</c> file, in UTF-8.</summary>
    /// <param name="path">The path of the file.</param>
    public void Save(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        File.WriteAllText(path, ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    // A lone CR does not end a line, but it would when the name is written
    private static string GetComponentName(ContentLine line) => line.Value.Replace('\r', ' ').Trim();

    private static void SetCalendar(CalendarComponent component, VCalendar calendar)
    {
        component.Calendar = calendar;
        foreach (var child in component.Components)
        {
            SetCalendar(child, calendar);
        }
    }
}
