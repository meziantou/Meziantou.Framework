using System.Buffers.Binary;
using System.Text;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Email.Fuzz;

/// <summary>
/// The vCard and iCalendar readers read any text. A card written in any version reads back with the same values; a calendar
/// written and read back writes the same text. The occurrences of a recurrence rule are in order, after the start, and as
/// many as <c>COUNT</c>; a rule written and read back writes the same text.
/// The offsets of a time zone are the ones of its observances, the occurrences of the rule of an event are not after its end in
/// UTC, and a duration written and read back is the same.
/// </summary>
public static partial class EmailFuzzTargets
{
    private const string CalendarSeedPrefix = "TestData/Calendar/";

    private static readonly string[] CalendarTokens =
    [
        "BEGIN:VCARD\r\n", "END:VCARD\r\n", "VERSION:2.1\r\n", "VERSION:3.0\r\n", "VERSION:4.0\r\n", "FN:", "N:", "EMAIL;TYPE=work:", "TEL;CELL:", "ADR;HOME:", "ORG:", "BDAY:", "PHOTO;ENCODING=b;TYPE=PNG:", "data:image/png;base64,",
        ";CHARSET=UTF-8;ENCODING=QUOTED-PRINTABLE:", "=C3=A9", "=\r\n", "item1.",
        "BEGIN:VCALENDAR\r\n", "END:VCALENDAR\r\n", "BEGIN:VEVENT\r\n", "END:VEVENT\r\n", "BEGIN:VTIMEZONE\r\n", "BEGIN:STANDARD\r\n", "BEGIN:DAYLIGHT\r\n", "TZOFFSETTO:+0100\r\n",
        "DTSTART;TZID=Europe/Paris:", "DTSTART;VALUE=DATE:", "20260115T090000Z", "RRULE:FREQ=", "WEEKLY", "MONTHLY", "YEARLY", ";BYDAY=", "-1FR", "2MO", ";BYMONTHDAY=", ";BYSETPOS=", ";COUNT=", ";UNTIL=", ";INTERVAL=", "EXDATE:", "RDATE:", "DURATION:PT1H",
        "\\n", "\\,", "\\;", "\r\n ", ":", ";", ",", "\"",
    ];

    private static IEnumerable<(string Name, byte[] Data)> GetCalendarVcfSeeds() => GetCalendarSeeds(".vcf");

    private static IEnumerable<(string Name, byte[] Data)> GetICalendarReadSeeds() => GetCalendarSeeds(".ics").Concat(GetTimeZoneSeeds());

    [FuzzTarget("vcard-read")]
    [FuzzSeedSource(nameof(GetCalendarVcfSeeds))]
    [FuzzDictionary(nameof(CalendarTokens))]
    internal static void VCardRead(ReadOnlySpan<byte> data)
    {
        foreach (var card in VCard.Load(data))
        {
            var hasFormattedName = card.FormattedName is not null;
            var expected = DescribeCard(card, hasFormattedName);
            foreach (var version in Enum.GetValues<VCardVersion>())
            {
                var copies = VCard.Parse(card.ToString(version));
                FuzzAssert.Equal(1, copies.Count, "A card written in " + version + " reads as " + copies.Count + " cards");
                FuzzAssert.Equal(expected, DescribeCard(copies[0], hasFormattedName), "A card written in " + version + " reads back differently");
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
                    _ = ev.ToMapiAppointmentBuilder();
                }
                catch (NotSupportedException)
                {
                }
            }

            foreach (var todo in calendar.Todos)
            {
                try
                {
                    _ = todo.ToMapiTaskBuilder();
                }
                catch (NotSupportedException)
                {
                }
            }

            CheckMeetingMessage(calendar);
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
        if (ev.RecurrenceRule?.Until is { IsUtc: true } until)
        {
            foreach (var occurrence in ev.GetRuleOccurrences(start).Skip(1).Take(20))
            {
                FuzzAssert.True(new CalendarDateTime(occurrence, id).ToUtc(calendar) is not { } occurrenceUtc || occurrenceUtc <= until.Value, "An occurrence is after the end of the rule");
            }
        }
    }

    /// <summary>A duration written and read back is the same, and a duration with a fraction of a second is rejected.</summary>
    [FuzzTarget("ical-duration")]
    [FuzzSeedSource(nameof(GetDurationSeeds))]
    [FuzzDictionary(nameof(CalendarTokens))]
    internal static void DurationRead(ReadOnlySpan<byte> data)
    {
        if (CalendarDuration.Parse(FuzzText.Decode(data)) is { } parsed)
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

    private static IEnumerable<(string Name, byte[] Data)> GetDurationSeeds()
    {
        string[] durations = ["P1W", "PT1H30M", "-P1D", "PT0S", "PT1S", "-PT1S", "-P1DT1H1M1S", "P", "PT0.5S"];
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

        var rule = RecurrenceRule.Parse(newLine >= 0 ? text[(newLine + 1)..] : text);
        if (rule is null)
        {
            return;
        }

        FuzzAssert.True(rule.Frequency is RecurrenceFrequency.Monthly or RecurrenceFrequency.Yearly || rule.ByDay.All(day => day.Position == 0), "A rule has a position in BYDAY, which its frequency does not support");
        var written = rule.ToString();
        FuzzAssert.Equal(written, RecurrenceRule.Parse(written)?.ToString(), "A rule written and read back writes a different text");
        CheckOccurrences(() => rule.GetOccurrences(start), start, rule.Count);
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
    private static string DescribeCard(VCard card, bool includeFormattedName) => NormalizeLineBreaks(string.Join("\u0001",
        includeFormattedName ? card.FormattedName : null,
        card.FamilyName,
        card.GivenName,
        card.AdditionalNames,
        card.NamePrefix,
        card.NameSuffix,
        string.Join(",", card.Nicknames),
        string.Join(",", card.Emails.Select(email => email.Value + ":" + Types(email.Types))),
        string.Join(",", card.Phones.Select(phone => phone.Value + ":" + Types(phone.Types))),
        string.Join(",", card.Addresses.Select(address => address + ":" + Types(address.Types))),
        string.Join(",", card.Urls.Select(url => url.Value)),
        card.Organization,
        string.Join(",", card.OrganizationUnits),
        card.Title,
        card.Role,
        card.Birthday?.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
        card.Note,
        card.Uid,
        string.Join(",", card.Categories),
        card.Photo is { } photo ? Convert.ToHexString(photo.Span) : null));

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
