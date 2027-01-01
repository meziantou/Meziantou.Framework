using System.Globalization;
using System.Text;

namespace Meziantou.Framework.Email.Tests;

/// <summary>Tests of vCard and iCalendar: the files of TestData/Calendar, the recurrence rules, and the conversions to and from the items of Outlook.</summary>
public sealed class CalendarTests
{
    public static TheoryData<string> VCardFiles => ["contacts-21.vcf", "contacts-30.vcf", "contacts-40.vcf"];

    public static TheoryData<string> Rules =>
    [
        "FREQ=DAILY;COUNT=10",
        "FREQ=DAILY;INTERVAL=3;COUNT=12",
        "FREQ=DAILY;BYMONTH=1,2;COUNT=40",
        "FREQ=WEEKLY;COUNT=10",
        "FREQ=WEEKLY;INTERVAL=2;BYDAY=TU,TH;COUNT=12",
        "FREQ=WEEKLY;BYDAY=MO,TU,WE,TH,FR;COUNT=20",
        "FREQ=WEEKLY;INTERVAL=2;BYDAY=MO,SU;WKST=SU;COUNT=10",
        "FREQ=MONTHLY;COUNT=12",
        "FREQ=MONTHLY;BYMONTHDAY=31;COUNT=10",
        "FREQ=MONTHLY;BYMONTHDAY=-1;COUNT=12",
        "FREQ=MONTHLY;BYMONTHDAY=1,15;COUNT=12",
        "FREQ=MONTHLY;BYDAY=2TU;COUNT=12",
        "FREQ=MONTHLY;BYDAY=-1FR;COUNT=12",
        "FREQ=MONTHLY;BYDAY=MO,TU,WE,TH,FR;BYSETPOS=-1;COUNT=12",
        "FREQ=MONTHLY;BYDAY=FR;BYMONTHDAY=13;COUNT=5",
        "FREQ=MONTHLY;INTERVAL=3;BYDAY=1MO;COUNT=8",
        "FREQ=YEARLY;COUNT=5",
        "FREQ=YEARLY;BYMONTH=3;BYDAY=-1SU;COUNT=5",
        "FREQ=YEARLY;BYMONTH=1,7;BYMONTHDAY=4;COUNT=8",
        "FREQ=YEARLY;BYDAY=20MO;COUNT=4",
        "FREQ=YEARLY;BYMONTH=11;BYDAY=TH;BYSETPOS=4;COUNT=5",
        "FREQ=WEEKLY;BYDAY=WE;UNTIL=20260401T090000",
        "FREQ=MONTHLY;BYMONTHDAY=29;UNTIL=20280301T090000",
    ];

    internal static string GetPath(string fileName) => Path.Combine(AppContext.BaseDirectory, "TestData", "Calendar", fileName);

    // The rules of python-dateutil whose occurrences differ. Remove a rule from the list when its occurrences are the ones dateutil expects.

    // [RFC 5545] 3.3.10: BYDAY must not have a position with FREQ=WEEKLY and FREQ=DAILY. dateutil ignores the position
    private static readonly HashSet<string> DateutilRejectedRules = new(StringComparer.Ordinal)
    {
        "testWeeklyByNWeekDay",
        "testWeeklyByMonthAndNWeekDay",
        "testDailyByNWeekDay",
        "testDailyByMonthAndNWeekDay",

        // [RFC 5545] 3.3.10: BYMONTHDAY must not be used with FREQ=WEEKLY
        "testWeeklyByMonthDay",
        "testWeeklyByMonthAndMonthDay",
        "testWeeklyByMonthDayAndWeekDay",
        "testWeeklyByMonthAndMonthDayAndWeekDay",
    };

    public static TheoryData<string> DateutilRules => [.. File.ReadLines(GetPath("dateutil-rrule.tsv")).Select(line => line[..line.IndexOf('\t', StringComparison.Ordinal)])];

    [Theory]
    [MemberData(nameof(VCardFiles))]
    public void VCard_RoundTrip(string fileName)
    {
        var cards = VCard.Load(GetPath(fileName));
        foreach (var version in Enum.GetValues<VCardVersion>())
        {
            foreach (var card in cards)
            {
                var text = card.ToString(version);
                var copy = VCard.Parse(text).Single();
                Assert.Equal(Describe(card), Describe(copy));
                Assert.Equal(version, copy.Version);
                Assert.Equal(card.Photo?.ToArray(), copy.Photo?.ToArray());
            }
        }
    }

    [Fact]
    public void RecurrenceRule_SetterRejectsPartsThatCannotBeUsedTogether()
    {
        var rule = RecurrenceRule.Parse("FREQ=DAILY;COUNT=3");
        var ev = new VEvent { RecurrenceRule = rule };
        var todo = new VTodo { RecurrenceRule = rule };
        RecurrenceRule[] invalidRules =
        [
            rule with { EndDate = new DateTime(2026, 3, 1) },
            RecurrenceRule.Parse("FREQ=WEEKLY") with { ByMonthDays = [1] },
            RecurrenceRule.Parse("FREQ=MONTHLY") with { BySetPositions = [1] },
        ];
        foreach (var invalidRule in invalidRules)
        {
            Assert.Throws<ArgumentException>(() => ev.RecurrenceRule = invalidRule);
            Assert.Throws<ArgumentException>(() => todo.RecurrenceRule = invalidRule);
        }

        // The previous rule is kept
        Assert.Equal(rule, ev.RecurrenceRule);
        Assert.Equal(rule, todo.RecurrenceRule);

        ev.RecurrenceRule = null;
        Assert.Null(ev.GetProperty("RRULE"));
    }

    [Fact]
    public void VCard_Snippet()
    {
        var path = GetPath("contacts-30.vcf");

        #region VCard_Usage
        var card = VCard.Load(path).Single();
        Assert.Equal("Mary Ann O'Brien", card.FormattedName);
        Assert.Equal("Example, Ltd.", card.Organization);
        Assert.Equal("mary@example.com", card.Emails.First(email => email.HasType("pref")).Value);
        Assert.Equal("Springfield", card.Addresses.Single().Locality);

        // The card in another version of the format
        var text = card.ToString(VCardVersion.V40);
        Assert.Contains("EMAIL;PREF=1;TYPE=internet,work:mary@example.com", text, StringComparison.Ordinal);
        #endregion

        Assert.Contains(card.OtherProperties, property => property.Name == "X-CUSTOM" && property.GetParameter("X-PARAM") == "a:b");
        Assert.Contains("item1.X-ABLABEL:Home", text, StringComparison.Ordinal);
    }

    [Fact]
    public void VCard_21()
    {
        var cards = VCard.Load(GetPath("contacts-21.vcf"));
        Assert.HasCount(2, cards);
        var card = cards[0];
        Assert.Equal(VCardVersion.V21, card.Version);
        Assert.Equal("Müller", card.FamilyName);
        Assert.Equal("Dr. Jürgen Müller", card.FormattedName);
        Assert.Equal("First line\nSecond line", card.Note);
        Assert.Equal("Hauptstraße 1", card.Addresses.Single().Street);
        Assert.Equal(new DateOnly(1980, 4, 15), card.Birthday);
        Assert.Equal(["work", "voice"], card.Phones[0].Types);

        // vCard 2.1 writes the values that are not ASCII in quoted-printable
        var text = card.ToString(VCardVersion.V21);
        Assert.Contains("N;CHARSET=UTF-8;ENCODING=QUOTED-PRINTABLE:M=C3=BCller;J=C3=BCrgen;;Dr.;", text, StringComparison.Ordinal);
        Assert.Contains("TEL;WORK;VOICE:+49 30 1234567", text, StringComparison.Ordinal);
    }

    [Fact]
    public void VCard_PstContact()
    {
        var contact = Assert.IsType<MapiContact>(MsgFile.Load(MsgFileTests.GetPath("poi-msgClassContact.msg")));
        var card = VCard.FromMapi(contact);
        Assert.Equal(contact.DisplayName, card.FormattedName);
        Assert.Equal(contact.EmailAddresses, card.Emails.Select(email => email.Value));

        // The card written as an .msg file reads back with the same values
        var copy = Assert.IsType<MapiContact>(MsgFile.Load(MsgFile.ToByteArray(card.ToMapiContactBuilder())));
        Assert.Equal(Describe(card), Describe(VCard.FromMapi(copy)));
    }

    [Fact]
    public void VEvent_GetOccurrences_RecurrenceDateBeforeStart()
    {
        // RDATE adds dates to the recurrence set, also before the start
        var text = "BEGIN:VEVENT\r\nUID:test\r\nDTSTAMP:20260101T000000Z\r\nDTSTART:20260110T090000\r\nRRULE:FREQ=DAILY;COUNT=2\r\nRDATE:20260105T090000,20260110T090000,20260120T090000\r\nEND:VEVENT\r\n";
        var calendar = VCalendar.Parse("BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:test\r\n" + text + "END:VCALENDAR\r\n").Single();
        var actual = calendar.Events.Single().GetOccurrences().ToList();
        Assert.Equal([new DateTime(2026, 1, 5, 9, 0, 0), new DateTime(2026, 1, 10, 9, 0, 0), new DateTime(2026, 1, 11, 9, 0, 0), new DateTime(2026, 1, 20, 9, 0, 0)], actual);
    }

    /// <summary>Reads a rule as the property of an event does.</summary>
    private static RecurrenceRule? ParseRule(string rule)
    {
        var ev = new VEvent();
        ev.SetValue("RRULE", rule);
        return ev.RecurrenceRule;
    }

    private static List<DateTime> GetOccurrences(string rule, DateTime start, int maxCount = 200, bool isDate = false)
    {
        var ev = new VEvent { Start = new CalendarDateTime(start, isDate: isDate) };
        ev.SetValue("RRULE", rule);
        return [.. ev.GetOccurrences().Take(maxCount)];
    }

    [Theory]
    [MemberData(nameof(Rules))]
    public void RecurrenceRule_RoundTrip(string rule)
    {
        foreach (var start in new[] { "20260115T090000", "20260131T170000", "20280229T080000", "20251231T235900" })
        {
            var text = $"BEGIN:VEVENT\r\nUID:test\r\nDTSTAMP:20260101T000000Z\r\nDTSTART:{start}\r\nRRULE:{rule}\r\nEND:VEVENT\r\n";
            var calendar = VCalendar.Parse("BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:test\r\n" + text + "END:VCALENDAR\r\n").Single();
            var ev = calendar.Events.Single();
            var actual = ev.GetOccurrences().Take(60).ToList();

            // [RFC 5545] 3.8.5.3: the start is the first occurrence, even when the rule does not give it
            Assert.Equal(ev.Start!.Value.Value, actual[0]);
            Assert.Equal(actual.Order(), actual);
            Assert.Equal(actual.Distinct(), actual);

            var written = ParseRule(rule)!.ToString();
            Assert.Equal(written, ParseRule(written)!.ToString());
            Assert.Equal(actual, GetOccurrences(written, ev.Start.Value.Value, 60));
        }
    }

    [Theory]
    [MemberData(nameof(DateutilRules))]
    public void RecurrenceRule_MatchesDateutil(string name)
    {
        // The rules of the tests of python-dateutil, with the occurrences they expect
        var fields = File.ReadLines(GetPath("dateutil-rrule.tsv")).Select(line => line.Split('\t')).Single(fields => fields[0] == name);
        var start = ParseDateTime(fields[1]);
        var expected = fields[3] is "-" ? [] : fields[3].Split(',').Select(ParseDateTime).ToList();
        if (DateutilRejectedRules.Contains(name))
        {
            Assert.Null(ParseRule(fields[2]));
            return;
        }

        var rule = ParseRule(fields[2])!;
        var actual = GetOccurrences(fields[2], start, int.MaxValue);
        if (expected.FirstOrDefault() != start)
        {
            // [RFC 5545] 3.8.5.3: the start is the first occurrence, and counts in COUNT, even when the rule does not give it; dateutil does not count it
            Assert.Equal(start, actual[0]);
            actual.RemoveAt(0);
            if (rule.Occurrences is { } count)
            {
                expected = [.. expected.Take(count - 1)];
            }
        }

        Assert.Equal(expected, actual);

        static DateTime ParseDateTime(string value) => DateTime.ParseExact(value, "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture);
    }

    [Theory]
    [InlineData("FREQ=YEARLY;BYDAY=MO,TU,TH", "FREQ=YEARLY;BYDAY=TH,MO,TU,MO,TH,TU")]
    [InlineData("FREQ=YEARLY;BYDAY=1MO,-1MO,53TH,-53TH", "FREQ=YEARLY;BYDAY=53TH,-1MO,1MO,-1MO,-53TH,53TH,1MO,-53TH")]
    [InlineData("FREQ=YEARLY;BYDAY=TU;BYMONTHDAY=1,-3", "FREQ=YEARLY;BYDAY=2TU,TU,-1TU,TU;BYMONTHDAY=-3,1,1,-3")]
    [InlineData("FREQ=YEARLY;BYDAY=FR;BYMONTHDAY=31,-31", "FREQ=YEARLY;BYDAY=FR,FR;BYMONTHDAY=-31,31,-31,31")]
    [InlineData("FREQ=YEARLY;BYMONTH=2,3;BYDAY=5MO,-5MO", "FREQ=YEARLY;BYMONTH=3,2,3;BYDAY=-5MO,5MO,-5MO,5MO,6MO,-6MO")]
    [InlineData("FREQ=YEARLY;BYDAY=WE;BYSETPOS=2,-2", "FREQ=YEARLY;BYDAY=WE,WE;BYSETPOS=-2,2,2,-2")]
    [InlineData("FREQ=MONTHLY;BYDAY=1SA,-1SU", "FREQ=MONTHLY;BYDAY=-1SU,1SA,1SA,-1SU")]
    [InlineData("FREQ=MONTHLY;BYMONTHDAY=29,-1", "FREQ=MONTHLY;BYMONTHDAY=-1,29,-1,29")]
    [InlineData("FREQ=WEEKLY;BYDAY=MO,FR;BYMONTH=1,6", "FREQ=WEEKLY;BYDAY=FR,MO,MO,FR;BYMONTH=6,1,1,6")]
    [InlineData("FREQ=DAILY;BYDAY=SU;BYMONTH=1,6", "FREQ=DAILY;BYDAY=SU,SU;BYMONTH=6,1,6,1")]
    public void RecurrenceRule_RepeatedValues(string rule, string ruleWithRepeatedValues)
    {
        foreach (var start in new[] { new DateTime(2026, 1, 15, 9, 0, 0), new DateTime(2028, 2, 29, 8, 0, 0), new DateTime(9995, 12, 31, 0, 0, 0) })
        {
            var expected = GetOccurrences(rule, start, 100);
            var actual = GetOccurrences(ruleWithRepeatedValues, start, 100);
            Assert.Equal(expected, actual);
        }
    }

    [Fact]
    public void RecurrenceRule_ManyRepeatedValuesWithoutOccurrence()
    {
        // At most one Monday per month is the third last day of the month, so the year never has a 13th date: every year is searched.
        // The time to search a year must not depend on the number of repeated values.
        var days = string.Join(',', Enumerable.Repeat("MO", 100_000));
        var monthDays = string.Join(',', Enumerable.Repeat("-3", 100_000));
        var positions = string.Join(',', Enumerable.Repeat("13", 100_000));
        var start = new DateTime(2026, 1, 15, 9, 0, 0);
        foreach (var frequency in new[] { "YEARLY", "MONTHLY" })
        {
            Assert.Equal([start], GetOccurrences($"FREQ={frequency};BYDAY={days};BYMONTHDAY={monthDays};BYSETPOS=13", start));
            Assert.Equal([start], GetOccurrences($"FREQ={frequency};BYDAY=MO;BYMONTHDAY=-3;BYSETPOS={positions}", start));
        }
    }

    [Fact]
    public void VEvent_GetOccurrences_Snippet()
    {
        #region VEvent_GetOccurrences
        var ev = new VEvent
        {
            Start = new CalendarDateTime(new DateTime(2026, 1, 15, 17, 0, 0)),
            RecurrenceRule = RecurrenceRule.Parse("FREQ=MONTHLY;BYDAY=-1FR;COUNT=3"),
        };

        // The start of the event is its first occurrence, and counts in COUNT, even when it is not a last Friday
        Assert.Equal([new DateTime(2026, 1, 15, 17, 0, 0), new DateTime(2026, 1, 30, 17, 0, 0), new DateTime(2026, 2, 27, 17, 0, 0)], ev.GetOccurrences());
        #endregion

        Assert.Null(ParseRule("COUNT=3"));
        Assert.Null(ParseRule("FREQ=WEEKLY;BYDAY=XX"));
        Assert.Equal("FREQ=DAILY;BYHOUR=9,17", ParseRule("FREQ=DAILY;BYHOUR=9,17")!.ToString());
    }

    [Fact]
    public void ICalendar_Snippet()
    {
        var path = GetPath("calendar.ics");

        #region VCalendar_Usage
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
        #endregion

        Assert.Contains("DTSTART:20260601T140000Z", text, StringComparison.Ordinal);
        Assert.HasCount(4, ev.GetOccurrences());
    }

    [Fact]
    public void ICalendar_RoundTrip()
    {
        var text = File.ReadAllText(GetPath("calendar.ics"));
        var calendar = VCalendar.Parse(text).Single();
        var written = calendar.ToString();

        // The writer folds the lines longer than 75 bytes, which the file does not
        Assert.Equal(text, written.Replace("\r\n ", "", StringComparison.Ordinal));
        Assert.Equal(written, VCalendar.Parse(written).Single().ToString());
    }

    [Fact]
    public void ICalendar_LineBreaksInValues_AreEscaped()
    {
        var calendar = new VCalendar();
        var ev = calendar.Add(new VEvent
        {
            Uid = "u1\rEND:VEVENT\rBEGIN:VEVENT\rSUMMARY:injected",
            Summary = "a\rb",
            Status = "CONFIRMED\r\nX-INJ:1",
        });
        ev.AddAttendee(new CalendarAttendee("bob@example.com\rX-INJ:2", "Bob\rX-INJ:3", "REQ-PARTICIPANT\nX-INJ:4"));
        var text = calendar.ToString();

        Assert.DoesNotMatch(@"\r(?!\n)|(?<!\r)\n", text);
        Assert.DoesNotContain("\nX-INJ", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\nSUMMARY:injected", text, StringComparison.Ordinal);

        var copy = VCalendar.Parse(text).Single();
        var copyEvent = copy.Events.Single();
        Assert.Equal("a\nb", copyEvent.Summary);
        Assert.Equal("u1\\nEND:VEVENT\\nBEGIN:VEVENT\\nSUMMARY:injected", copyEvent.Uid);
        var attendee = copyEvent.Attendees.Single();
        Assert.Equal("Bob\nX-INJ:3", attendee.Name);
        Assert.Equal("REQ-PARTICIPANT\nX-INJ:4", attendee.Role);
        Assert.Equal(text, copy.ToString());
    }

    [Theory]
    [InlineData(VCardVersion.V21)]
    [InlineData(VCardVersion.V30)]
    [InlineData(VCardVersion.V40)]
    public void VCard_LineBreaksInParameters_AreEscaped(VCardVersion version)
    {
        var card = new VCard { FormattedName = "Alice" };
        card.Phones.Add(new VCardValue("+1 555 0100", "cell\rX-INJ:1"));
        var other = new ContentLine("X-CUSTOM", "value\rX-INJ:2");
        other.Parameters.Add(new ContentLineParameter(name: null, "a\rX-INJ:3"));
        card.OtherProperties.Add(other);
        var text = card.ToString(version);

        Assert.DoesNotMatch(@"\r(?!\n)|(?<!\r)\n", text);
        Assert.DoesNotContain("\nX-INJ", text, StringComparison.Ordinal);
        Assert.Equal("Alice", VCard.Parse(text).Single().FormattedName);
    }

    [Fact]
    public void VTimeZone_Offsets()
    {
        var calendar = VCalendar.Load(GetPath("calendar.ics")).Single();
        var paris = calendar.FindTimeZone("Europe/Paris")!;
        Assert.Equal(TimeSpan.FromHours(1), paris.GetUtcOffset(new DateTime(2026, 1, 15, 12, 0, 0)));
        Assert.Equal(TimeSpan.FromHours(2), paris.GetUtcOffset(new DateTime(2026, 7, 15, 12, 0, 0)));
        Assert.Equal(TimeSpan.FromHours(2), paris.GetUtcOffset(new DateTime(2026, 3, 29, 3, 0, 0)));
        Assert.Equal(TimeSpan.FromHours(1), paris.GetUtcOffset(new DateTime(2026, 10, 25, 3, 0, 0)));
        Assert.Equal(TimeSpan.FromHours(1), paris.GetUtcOffset(new DateTime(1960, 1, 1)));
    }

    [Theory]
    [InlineData("2026-03-29T01:59:59", "2026-03-29T00:59:59")]
    [InlineData("2026-03-29T02:00:00", "2026-03-29T01:00:00")] // In the gap: the offset before the transition
    [InlineData("2026-03-29T02:30:00", "2026-03-29T01:30:00")]
    [InlineData("2026-03-29T02:59:59", "2026-03-29T01:59:59")]
    [InlineData("2026-03-29T03:00:00", "2026-03-29T01:00:00")]
    [InlineData("2026-10-25T01:59:59", "2026-10-24T23:59:59")]
    [InlineData("2026-10-25T02:00:00", "2026-10-25T00:00:00")] // In the overlap: the first one
    [InlineData("2026-10-25T02:59:59", "2026-10-25T00:59:59")]
    [InlineData("2026-10-25T03:00:00", "2026-10-25T02:00:00")]
    public void CalendarDateTime_ToUtc_Transitions(string local, string utc)
    {
        var calendar = VCalendar.Load(GetPath("calendar.ics")).Single();
        var value = new CalendarDateTime(DateTime.Parse(local, CultureInfo.InvariantCulture), "Europe/Paris");
        Assert.Equal(DateTime.Parse(utc, CultureInfo.InvariantCulture), value.ToUtc(calendar));
    }

    [Theory]
    [InlineData("0001-01-01T00:00:00", "+0100")]
    [InlineData("9999-12-31T23:59:59", "-0100")]
    public void CalendarDateTime_ToUtc_OutOfRange(string local, string offset)
    {
        var calendar = CreateCalendar(CreateFixedTimeZone("Test", offset));
        Assert.Null(new CalendarDateTime(DateTime.Parse(local, CultureInfo.InvariantCulture), "Test").ToUtc(calendar));
    }

    [Theory]
    [InlineData("20261025T010000Z", 1)] // The onset is 01:00Z: the end is inclusive
    [InlineData("20261025T005959Z", 2)]
    public void VTimeZone_UntilInUtc(string until, int expectedOffset)
    {
        var timeZone = GetParisTimeZone("FREQ=YEARLY;BYMONTH=3;BYDAY=-1SU", $"FREQ=YEARLY;BYMONTH=10;BYDAY=-1SU;UNTIL={until}");
        Assert.Equal(TimeSpan.FromHours(expectedOffset), timeZone.GetUtcOffset(new DateTime(2026, 11, 1)));
    }

    [Theory]
    [InlineData("BYHOUR=2")]
    [InlineData("BYHOUR=02;BYMINUTE=0;BYSECOND=00")]
    [InlineData("BYHOUR=3")]
    public void VTimeZone_TimeOfRule(string parts)
    {
        var timeZone = GetParisTimeZone("FREQ=YEARLY;BYMONTH=3;BYDAY=-1SU;" + parts, "FREQ=YEARLY;BYMONTH=10;BYDAY=-1SU");
        Assert.Equal(TimeSpan.FromHours(2), timeZone.GetUtcOffset(new DateTime(2026, 7, 1)));
        Assert.Equal(TimeSpan.FromHours(1), timeZone.GetUtcOffset(new DateTime(2026, 12, 1)));
    }

    [Theory]
    [InlineData("FREQ=YEARLY;BYMONTH=3;BYDAY=-1SU;BYHOUR=2,3")]
    [InlineData("RSCALE=CHINESE;FREQ=YEARLY")]
    [InlineData("FREQ=HOURLY")]
    public void VTimeZone_UnsupportedRule(string rule)
    {
        var timeZone = GetParisTimeZone(rule, "FREQ=YEARLY;BYMONTH=10;BYDAY=-1SU");
        var date = new DateTime(2026, 7, 1);
        Assert.Throws<NotSupportedException>(() => timeZone.GetUtcOffset(date));
        Assert.Throws<NotSupportedException>(() => new CalendarDateTime(date, "Test").ToUtc(timeZone.Calendar));

        // The message is kept, but not as a meeting message
        var ev = timeZone.Calendar!.Add(new VEvent { Uid = "test", Start = new CalendarDateTime(date, "Test") });
        Assert.Throws<NotSupportedException>(() => ev.ToMapiAppointmentBuilder());
        timeZone.Calendar.Method = "REQUEST";
        var builder = new EmailMessage { Subject = "Subject", CalendarBody = timeZone.Calendar.ToString() }.ToMapiBuilder();
        Assert.Equal("Subject", builder.Subject);
        Assert.IsNotAssignableTo<MapiMeetingMessageBuilder>(builder);
    }

    [Theory]
    [InlineData("20261025T010000Z", 2)]
    [InlineData("20261025T003000Z", 2)] // October 25 02:30 is 00:30Z, the first one
    [InlineData("20261025T002959Z", 1)]
    [InlineData("20261026T012959Z", 2)]
    [InlineData("20261026T013000Z", 3)]
    public void VEvent_GetOccurrences_UntilInUtc(string until, int expectedCount)
    {
        var calendar = VCalendar.Load(GetPath("calendar.ics")).Single();
        var ev = calendar.Add(new VEvent
        {
            Start = new CalendarDateTime(new DateTime(2026, 10, 24, 2, 30, 0), "Europe/Paris"),
            RecurrenceRule = RecurrenceRule.Parse("FREQ=DAILY;UNTIL=" + until),
        });
        Assert.Equal(Enumerable.Range(0, expectedCount).Select(day => new DateTime(2026, 10, 24 + day, 2, 30, 0)), ev.GetOccurrences());

        // The last occurrence of the rule is also the one of the pattern of Outlook
        Assert.Equal(new DateTime(2026, 10, 23 + expectedCount), ev.ToMapiAppointmentBuilder().Recurrence!.EndDate);
    }

    [Theory]
    [InlineData("20260328T013000Z", 1)]
    [InlineData("20260329T012959Z", 1)]
    [InlineData("20260329T013000Z", 2)] // March 29 02:30 does not exist: it is 01:30Z
    public void VEvent_GetOccurrences_UntilInUtc_Gap(string until, int expectedCount)
    {
        var calendar = VCalendar.Load(GetPath("calendar.ics")).Single();
        var ev = calendar.Add(new VEvent
        {
            Start = new CalendarDateTime(new DateTime(2026, 3, 28, 2, 30, 0), "Europe/Paris"),
            RecurrenceRule = RecurrenceRule.Parse("FREQ=DAILY;UNTIL=" + until),
        });
        Assert.HasCount(expectedCount, ev.GetOccurrences());
    }

    [Fact]
    public void VEvent_GetOccurrences_DatesInOtherTimeZone()
    {
        var calendar = CreateCalendar(
            CreateFixedTimeZone("One", "+0100") +
            CreateFixedTimeZone("Two", "+0200") +
            "BEGIN:VEVENT\r\nDTSTART;TZID=Two:20260101T003000\r\nDTEND;TZID=Two:20260101T013000\r\nRRULE:FREQ=DAILY;COUNT=3\r\nEXDATE;TZID=One:20260101T233000\r\nRDATE;TZID=One:20260109T080000\r\nRDATE;TZID=Unknown:20260110T080000\r\nRDATE:20260111T080000\r\nRDATE:20260112T080000Z\r\nEND:VEVENT\r\n");
        var ev = calendar.Events.Single();
        Assert.Equal(
            [
                new DateTime(2026, 1, 1, 0, 30, 0),
                new DateTime(2026, 1, 3, 0, 30, 0),
                new DateTime(2026, 1, 9, 9, 0, 0),
                new DateTime(2026, 1, 10, 8, 0, 0), // The time zone is not defined
                new DateTime(2026, 1, 11, 8, 0, 0), // A floating time
                new DateTime(2026, 1, 12, 10, 0, 0),
            ],
            ev.GetOccurrences());
        Assert.Equal([new DateTime(2026, 1, 2)], ev.ToMapiAppointmentBuilder().Recurrence!.DeletedInstanceDates);
    }

    [Theory]
    [InlineData("20261024T023000", "20261025T003000Z", 1)]
    [InlineData("20261024T023000", "20261025T013000Z", 2)] // The second 02:30, which is not an occurrence
    [InlineData("20260328T023000", "20260329T013000Z", 1)] // 02:30 does not exist: it is 01:30Z
    [InlineData("20260328T023000", "20260329T003000Z", 2)]
    public void VEvent_GetOccurrences_ExceptionDateAroundTransition(string start, string exceptionDate, int expectedCount)
    {
        var calendar = VCalendar.Load(GetPath("calendar.ics")).Single();
        var ev = calendar.Add(new VEvent { Start = CalendarDateTime.Parse(start, "Europe/Paris"), RecurrenceRule = RecurrenceRule.Parse("FREQ=DAILY;COUNT=2") });
        ev.AddExceptionDate(CalendarDateTime.Parse(exceptionDate)!.Value);
        Assert.HasCount(expectedCount, ev.GetOccurrences());
    }

    [Theory]
    [InlineData(5_000_000)]
    [InlineData(-5_000_000)]
    [InlineData(15_000_000)]
    [InlineData(-15_000_000)]
    [InlineData(1)]
    [InlineData(long.MinValue)]
    [InlineData(long.MaxValue)]
    public void VEvent_Duration_FractionOfSecond(long ticks)
    {
        var ev = new VEvent();
        Assert.Throws<ArgumentException>(() => ev.Duration = TimeSpan.FromTicks(ticks));
        Assert.Null(ev.GetProperty("DURATION"));
    }

    [Theory]
    [InlineData(0, "PT0S")]
    [InlineData(1, "PT1S")]
    [InlineData(-1, "-PT1S")]
    [InlineData(-90061, "-P1DT1H1M1S")]
    [InlineData(3605, "PT1H0M5S")]
    [InlineData(86405, "P1DT5S")]
    [InlineData(7200, "PT2H")]
    public void VEvent_Duration(int seconds, string expected)
    {
        var ev = new VEvent { Duration = TimeSpan.FromSeconds(seconds) };
        Assert.Equal(expected, ev.GetProperty("DURATION")!.Value);
        Assert.Equal(TimeSpan.FromSeconds(seconds), ev.Duration);
    }

    [Theory]
    [InlineData("P1W", 7 * 86400)]
    [InlineData("-P2W", -14 * 86400)]
    [InlineData("+p1dt2h3m4s", 93784)]
    [InlineData("PT1H30S", 3630)]
    [InlineData("P0000000000000000000000001D", 86400)]
    [InlineData("P10675199DT2H48M5S", 922337203685)]
    [InlineData("-P10675199DT2H48M5S", -922337203685)]
    public void VEvent_Duration_Read(string value, long seconds)
    {
        Assert.Equal(TimeSpan.FromTicks(seconds * TimeSpan.TicksPerSecond), CreateEvent("DURATION:" + value).Duration);
    }

    [Theory]
    [InlineData("")]
    [InlineData("-")]
    [InlineData("P")]
    [InlineData("PT")]
    [InlineData("P1")]
    [InlineData("P1DT")]
    [InlineData("P1W1D")]
    [InlineData("P1D1W")]
    [InlineData("P1WT1H")]
    [InlineData("PT2M1H")]
    [InlineData("PT1H1H")]
    [InlineData("P1D1D")]
    [InlineData("P1H")]
    [InlineData("PT1D")]
    [InlineData("PT1H5")]
    [InlineData("PTT1H")]
    [InlineData("PT0.5S")]
    [InlineData("PT1\u017F")]
    [InlineData("P2635249153387078803W")]
    [InlineData("-P2635249153387078803W")]
    [InlineData("P1525029W")]
    [InlineData("P10675200D")]
    [InlineData("P10675199DT2H48M6S")]
    [InlineData("PT99999999999999999999999999999999999999999S")]
    public void VEvent_Duration_Invalid(string value)
    {
        Assert.Null(CreateEvent("DURATION:" + value).Duration);
    }

    [Theory]
    [InlineData("DAILY")]
    [InlineData("WEEKLY")]
    [InlineData("HOURLY")]
    public void RecurrenceRule_PositionOfDay_Rejected(string frequency)
    {
        Assert.Null(ParseRule($"FREQ={frequency};BYDAY=1MO"));
        Assert.Null(ParseRule($"BYDAY=TU,-1MO;FREQ={frequency}"));
        Assert.NotNull(ParseRule($"FREQ={frequency};BYDAY=MO"));
    }

    [Theory]
    [InlineData("FREQ=DAILY;BYMONTH=2;BYMONTHDAY=29", "2096-02-29", "2104-02-29")]
    [InlineData("FREQ=DAILY;BYMONTH=2;BYMONTHDAY=29;BYDAY=WE", "2096-02-29", "2108-02-29")]
    [InlineData("FREQ=MONTHLY;BYMONTH=2;BYMONTHDAY=29;BYDAY=MO", "2072-02-29", "2112-02-29")]
    public void RecurrenceRule_SparseOccurrences(string rule, string start, string expected)
    {
        Assert.Equal([ParseDate(start), ParseDate(expected)], GetOccurrences(rule + ";COUNT=2", ParseDate(start)));

        static DateTime ParseDate(string value) => DateTime.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    [Theory]
    [InlineData("FREQ=DAILY;BYMONTH=2;BYMONTHDAY=30")]
    [InlineData("FREQ=MONTHLY;BYMONTH=2;BYMONTHDAY=30")]
    [InlineData("FREQ=YEARLY;BYMONTH=2;BYMONTHDAY=30")]
    public void RecurrenceRule_Impossible(string rule)
    {
        var start = new DateTime(2026, 1, 15, 9, 0, 0);
        Assert.Equal([start], GetOccurrences(rule, start));
    }

    private static VTimeZone GetParisTimeZone(string daylightRule, string standardRule)
    {
        return CreateCalendar(
            "BEGIN:VTIMEZONE\r\nTZID:Test\r\n" +
            $"BEGIN:STANDARD\r\nDTSTART:20201025T030000\r\nTZOFFSETFROM:+0200\r\nTZOFFSETTO:+0100\r\nRRULE:{standardRule}\r\nEND:STANDARD\r\n" +
            $"BEGIN:DAYLIGHT\r\nDTSTART:20200329T020000\r\nTZOFFSETFROM:+0100\r\nTZOFFSETTO:+0200\r\nRRULE:{daylightRule}\r\nEND:DAYLIGHT\r\n" +
            "END:VTIMEZONE\r\n").FindTimeZone("Test")!;
    }

    private static string CreateFixedTimeZone(string id, string offset) => $"BEGIN:VTIMEZONE\r\nTZID:{id}\r\nBEGIN:STANDARD\r\nDTSTART:19700101T000000\r\nTZOFFSETFROM:{offset}\r\nTZOFFSETTO:{offset}\r\nEND:STANDARD\r\nEND:VTIMEZONE\r\n";

    private static VCalendar CreateCalendar(string content) => VCalendar.Parse("BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:test\r\n" + content + "END:VCALENDAR\r\n").Single();

    [Fact]
    public void ICalendar_Values()
    {
        var calendar = VCalendar.Load(GetPath("calendar.ics")).Single();
        var meeting = calendar.Events.First();
        Assert.Equal("Agenda:\n- news\n- plans, ideas", meeting.Description);
        Assert.Equal(new CalendarAttendee("alice@example.com", "Alice"), meeting.Organizer);
        Assert.Equal([new CalendarAttendee("bob@example.com", "Bob", "REQ-PARTICIPANT", "ACCEPTED"), new CalendarAttendee("carol@example.com", "Carol, C.", "OPT-PARTICIPANT")], meeting.Attendees);
        Assert.Equal(["Work", "Meetings"], meeting.Categories);
        var monthly = calendar.Events.Single(ev => ev.Uid == "monthly@example.com");
        Assert.Equal(TimeSpan.FromMinutes(90), monthly.Duration);
        var holiday = calendar.Events.Single(ev => ev.Uid == "holiday@example.com");
        Assert.True(holiday.IsAllDay);
        var todo = calendar.Todos.Single();
        Assert.Equal(40, todo.PercentComplete);
        Assert.Equal(CalendarDateTime.FromDate(new DateOnly(2026, 2, 15)), todo.Due);
    }

    [Fact]
    public void ICalendar_PstAppointment()
    {
        // A recurring appointment with deleted and modified occurrences, written as an iCalendar object, then back as an appointment
        using var file = PstFile.Open(Path.Combine(AppContext.BaseDirectory, "TestData", "Pst", "java-libpst-dist-list.pst"));
        var appointment = FindItems<MapiAppointment>(file.RootFolder).First(item => item.IsRecurring);
        var pattern = appointment.GetRecurrence()!;
        var calendar = new VCalendar();
        var master = calendar.AddAppointment(appointment);
        var text = calendar.ToString();
        var read = VCalendar.Parse(text).Single();
        Assert.HasCount(calendar.Events.Count(), read.Events);
        Assert.Equal(master.GetOccurrences().Take(20), read.Events.Single(ev => ev.RecurrenceId is null).GetOccurrences().Take(20));

        var builder = master.ToMapiAppointmentBuilder();
        Assert.Equal(appointment.Subject, builder.Subject);
        Assert.Equal(appointment.Start, builder.Start);
        Assert.Equal(appointment.End, builder.End);
        var copy = builder.Recurrence!;
        Assert.Equal(pattern.Frequency, copy.Frequency);
        Assert.Equal(pattern.PatternType, copy.PatternType);
        Assert.Equal(pattern.Period, copy.Period);
        Assert.Equal(pattern.DaysOfWeek, copy.DaysOfWeek);
        Assert.Equal(pattern.EndType, copy.EndType);
        Assert.Equal(pattern.FirstDateTime, copy.FirstDateTime);
        Assert.Equal(pattern.Exceptions.Count, calendar.Events.Count(ev => ev.RecurrenceId is not null));
    }

    [Fact]
    public void Meeting_Request()
    {
        #region MapiMeetingMessageBuilder_Usage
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
        #endregion

        Assert.Equal(new DateTime(2026, 3, 2, 9, 0, 0, DateTimeKind.Utc), request.Start);
        Assert.Equal("Room 1", request.Location);
        Assert.Equal(1, request.Sequence);
        Assert.True(request.IsMeeting);

        // The invitation written and read back
        var read = VCalendar.Parse(calendar.ToString()).Single();
        Assert.Equal("REQUEST", read.Method);
        var ev = Assert.Single(read.Events);
        Assert.Equal("meeting-42@example.com", ev.Uid);
        Assert.Equal(1, ev.Sequence);
        Assert.Equal("CONFIRMED", ev.Status);
        Assert.Equal("alice@example.com", ev.Organizer!.Address);
        Assert.Equal("bob@example.com", Assert.Single(ev.Attendees).Address);
    }

    [Theory]
    [InlineData("ACCEPTED", MapiMeetingMessageType.Accepted, "IPM.Schedule.Meeting.Resp.Pos")]
    [InlineData("TENTATIVE", MapiMeetingMessageType.Tentative, "IPM.Schedule.Meeting.Resp.Tent")]
    [InlineData("DECLINED", MapiMeetingMessageType.Declined, "IPM.Schedule.Meeting.Resp.Neg")]
    public void Meeting_Reply(string status, MapiMeetingMessageType expected, string messageClass)
    {
        // RFC 5546 3.2.3: the attendee sends the reply to the organizer
        var reply = VCalendar.Parse($"""
            BEGIN:VCALENDAR
            VERSION:2.0
            PRODID:-//Example//Example//EN
            METHOD:REPLY
            BEGIN:VEVENT
            UID:meeting-42@example.com
            DTSTAMP:20260301T090000Z
            DTSTART:20260302T090000Z
            DTEND:20260302T100000Z
            ORGANIZER;CN=Alice:mailto:alice@example.com
            ATTENDEE;CN=Bob;PARTSTAT={status}:mailto:bob@example.com
            END:VEVENT
            END:VCALENDAR
            """)[0];
        var message = Assert.IsType<MapiMeetingMessage>(MsgFile.Load(MsgFile.ToByteArray(reply.ToMapiMeetingMessageBuilder())));
        Assert.Equal(expected, message.MeetingMessageType);
        Assert.Equal(messageClass, message.MessageClass);
        Assert.Equal("bob@example.com", message.SenderEmailAddress);
        Assert.Equal("alice@example.com", message.Recipients.Single().EmailAddress);

        var calendar = new VCalendar();
        calendar.AddMeetingMessage(message);
        var read = VCalendar.Parse(calendar.ToString()).Single();
        Assert.Equal("REPLY", read.Method);
        var ev = Assert.Single(read.Events);
        Assert.Equal("alice@example.com", ev.Organizer!.Address);
        var attendee = Assert.Single(ev.Attendees);
        Assert.Equal("bob@example.com", attendee.Address);
        Assert.Equal(status, attendee.ParticipationStatus);
    }

    [Fact]
    public void Meeting_Cancellation()
    {
        var cancel = VCalendar.Parse("""
            BEGIN:VCALENDAR
            VERSION:2.0
            PRODID:-//Example//Example//EN
            METHOD:CANCEL
            BEGIN:VEVENT
            UID:meeting-42@example.com
            SEQUENCE:2
            DTSTAMP:20260301T100000Z
            DTSTART:20260302T090000Z
            DTEND:20260302T100000Z
            STATUS:CANCELLED
            ORGANIZER:mailto:alice@example.com
            ATTENDEE:mailto:bob@example.com
            END:VEVENT
            END:VCALENDAR
            """)[0];
        var message = Assert.IsType<MapiMeetingMessage>(MsgFile.Load(MsgFile.ToByteArray(cancel.ToMapiMeetingMessageBuilder())));
        Assert.Equal(MapiMeetingMessageType.Cancellation, message.MeetingMessageType);
        Assert.Equal("IPM.Schedule.Meeting.Canceled", message.MessageClass);
        Assert.Equal(MapiBusyStatus.Free, message.BusyStatus);
        Assert.Equal(2, message.Sequence);

        var calendar = new VCalendar();
        var ev = calendar.AddMeetingMessage(message);
        Assert.Equal("CANCEL", calendar.Method);
        Assert.Equal("CANCELLED", ev.Status);
        Assert.Equal("CANCELLED", Assert.Single(VCalendar.Parse(calendar.ToString()).Single().Events).Status);
    }

    [Theory]
    [InlineData("BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nUID:x\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n")]
    [InlineData("BEGIN:VCALENDAR\r\nMETHOD:PUBLISH\r\nBEGIN:VEVENT\r\nUID:x\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n")]
    [InlineData("BEGIN:VCALENDAR\r\nMETHOD:REQUEST\r\nEND:VCALENDAR\r\n")]
    [InlineData("BEGIN:VCALENDAR\r\nMETHOD:REPLY\r\nBEGIN:VEVENT\r\nUID:x\r\nATTENDEE;PARTSTAT=NEEDS-ACTION:mailto:a@b.c\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n")]
    public void Meeting_NotAMeetingMessage(string text)
    {
        Assert.Throws<InvalidOperationException>(() => VCalendar.Parse(text)[0].ToMapiMeetingMessageBuilder());
    }

    [Fact]
    public void Meeting_GlobalObjectIdentifier()
    {
        // [MS-OXCICAL] 2.1.3.1.1.20.26: the UID of Outlook is the hexadecimal identifier, without its instance date
        const string Header = "040000008200E00074C5B7101A82E008";
        var uid = Header + "07EA0302" + "C0E2F0E9B9D3D801" + "0000000000000000" + "10000000" + "C4A5E4E6E6AE4F4BA0E9D1A4B2A3C1F0";
        var builder = new MapiAppointmentBuilder { Subject = "x", Uid = uid };
        var item = Assert.IsType<MapiAppointment>(MsgFile.Load(MsgFile.ToByteArray(builder)));
        Assert.Equal(Header + "00000000" + uid[40..], item.Uid);

        // Another UID is kept as it is, after "vCal-Uid"
        builder.Uid = "040000008200E00074C5B7101A82E008-not-hex@example.com";
        Assert.Equal("040000008200E00074C5B7101A82E008-not-hex@example.com", Assert.IsType<MapiAppointment>(MsgFile.Load(MsgFile.ToByteArray(builder))).Uid);
        var id = (byte[])builder.Properties.Get(new MapiNamedProperty(MapiPropertySets.Meeting, 0x0003))!;
        Assert.Equal("vCal-Uid", Encoding.ASCII.GetString(id, 40, 8));

        // An event keeps its UID through an appointment
        var appointment = Assert.IsType<MapiAppointment>(MsgFile.Load(MsgFile.ToByteArray(VCalendar.Parse("BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nUID:event-1@example.com\r\nDTSTART:20260302T090000Z\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n")[0].Events.Single().ToMapiAppointmentBuilder())));
        Assert.Equal("event-1@example.com", new VCalendar().AddAppointment(appointment).Uid);
    }

    [Fact]
    public void GetUtcOffset_RuleWithTooManyOnsets_Throws()
    {
        // A daily rule from 1970 has more than 10,000 onsets before 2026: stopping the search would give a wrong offset
        var timeZone = VCalendar.Parse("BEGIN:VCALENDAR\r\nBEGIN:VTIMEZONE\r\nTZID:Test\r\nBEGIN:STANDARD\r\nDTSTART:19700101T030000\r\nTZOFFSETFROM:+0200\r\nTZOFFSETTO:+0100\r\nRRULE:FREQ=DAILY\r\nEND:STANDARD\r\nBEGIN:DAYLIGHT\r\nDTSTART:19700329T020000\r\nTZOFFSETFROM:+0100\r\nTZOFFSETTO:+0200\r\nRRULE:FREQ=YEARLY;BYMONTH=3;BYDAY=-1SU\r\nEND:DAYLIGHT\r\nEND:VTIMEZONE\r\nEND:VCALENDAR\r\n")[0].TimeZones.Single();

        Assert.Equal(TimeSpan.FromHours(1), timeZone.GetUtcOffset(new DateTime(1970, 6, 1)));
        Assert.Throws<NotSupportedException>(() => timeZone.GetUtcOffset(new DateTime(2026, 1, 15)));
    }

    [Fact]
    public void ToMapiAppointmentBuilder_DurationAfterMaxValue_EndsAtMaxValue()
    {
        var ev = VCalendar.Parse("BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nUID:long@example.com\r\nDTSTART:20260130T170000Z\r\nDURATION:PT4801996135M\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n")[0].Events.Single();

        Assert.Equal(DateTime.MaxValue, ev.ToMapiAppointmentBuilder().End);
    }

    [Fact]
    public void Meeting_OutlookAppointment()
    {
        // The appointment of Outlook of the test files: its UID is the identifier Outlook created
        var appointment = Assert.IsType<MapiAppointment>(MsgFile.Load(MsgFileTests.GetPath("poi-msgClassAppointment.msg")));
        var id = appointment.Properties.GetValueOrDefault<byte[]>(new MapiNamedProperty(MapiPropertySets.Meeting, 0x0023));
        Assert.NotNull(id);
        Assert.Equal(Convert.ToHexString(id), appointment.Uid);
        Assert.StartsWith("040000008200E00074C5B7101A82E008", appointment.Uid, StringComparison.Ordinal);
        Assert.Equal(appointment.Uid, new VCalendar().AddAppointment(appointment).Uid);
    }

    [Fact]
    public void Meeting_EmailMessage()
    {
        // A MIME invitation (iMIP, RFC 6047): the text/calendar alternative becomes a meeting request
        var invitation = new EmailMessage
        {
            Subject = "Project review",
            From = new MailboxAddress("Alice", "alice@example.com"),
            TextBody = "Let's review the project.",
            CalendarBody = "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//Example//Example//EN\r\nMETHOD:REQUEST\r\nBEGIN:VEVENT\r\nUID:meeting-42@example.com\r\nDTSTAMP:20260301T080000Z\r\nDTSTART:20260302T090000Z\r\nDTEND:20260302T100000Z\r\nSUMMARY:Project review\r\nORGANIZER:mailto:alice@example.com\r\nATTENDEE:mailto:bob@example.com\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n",
        };
        invitation.To.Add(new MailboxAddress("Bob", "bob@example.com"));
        var mime = invitation.ToMime().ToByteArray();

        // The calendar alternative has its method
        Assert.Contains("method=REQUEST", Encoding.UTF8.GetString(mime), StringComparison.Ordinal);

        var read = EmailMessage.FromMime(MimeMessage.Load(mime));
        Assert.NotNull(read.CalendarBody);
        Assert.Empty(read.Attachments);
        var request = Assert.IsType<MapiMeetingMessage>(MsgFile.Load(MsgFile.ToByteArray(read.ToMapiBuilder())));
        Assert.Equal(MapiMeetingMessageType.Request, request.MeetingMessageType);
        Assert.Equal("meeting-42@example.com", request.Uid);
        Assert.Equal("Project review", request.Subject);
        Assert.Equal("Let's review the project.", request.Body);
        Assert.Equal("Bob", request.Recipients.Single().DisplayName);

        // A meeting request of Outlook converts to a MIME invitation
        var back = EmailMessage.FromMapi(request);
        Assert.Contains("METHOD:REQUEST", back.CalendarBody, StringComparison.Ordinal);
        Assert.Contains("UID:meeting-42@example.com", back.CalendarBody, StringComparison.Ordinal);
        Assert.Contains("method=REQUEST", Encoding.UTF8.GetString(back.ToMime().ToByteArray()), StringComparison.Ordinal);
    }

    [Fact]
    public void ICalendar_PstTask()
    {
        var task = Assert.IsType<MapiTask>(MsgFile.Load(MsgFileTests.GetPath("poi-msgClassTask.msg")));
        var calendar = new VCalendar();
        var todo = calendar.AddTask(task);
        Assert.Equal(task.Subject, todo.Summary);
        var copy = Assert.IsType<MapiTask>(MsgFile.Load(MsgFile.ToByteArray(todo.ToMapiTaskBuilder())));
        Assert.Equal(task.Subject, copy.Subject);
        Assert.Equal(task.Status == MapiTaskStatus.Complete, copy.Status == MapiTaskStatus.Complete);
        Assert.Equal(task.PercentComplete, copy.PercentComplete, 2);
        Assert.Equal(task.Subject, VCalendar.Parse(calendar.ToString()).Single().Todos.Single().Summary);
    }

    [Fact]
    public void ICalendar_Invalid()
    {
        Assert.Empty(VCalendar.Parse("not a calendar"));
        var deep = string.Concat(Enumerable.Repeat("BEGIN:X\r\n", 40));
        Assert.Throws<InvalidEmailDataException>(() => VCalendar.Parse("BEGIN:VCALENDAR\r\n" + deep));
        var unclosed = VCalendar.Parse("BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nSUMMARY:Unclosed\r\n").Single();
        Assert.Equal("Unclosed", unclosed.Events.Single().Summary);
    }

    [Theory]
    [InlineData("X-A;X-B=QUOTED-PRINTABLE:a=", "a=")]
    [InlineData("X-A;X-QUOTED-PRINTABLE:a=", "a=")]
    [InlineData("X-A;ENCODING=QUOTED-PRINTABLE;ENCODING=8BIT:a=", "a=")]
    [InlineData("X-A;ENCODING=QUOTED-PRINTABLE;QUOTED-PRINTABLE:a=3D3D", "a=3D")]
    [InlineData("X-A;ENCODING=b;QUOTED-PRINTABLE:AA=\r\n EC=0D=0A=20AwQF", "AAECAwQF")]
    [InlineData("X-A;ENCODING=8BIT;QUOTED-PRINTABLE:a=0D=0A=20b", "a\\n b")]
    public void ICalendar_QuotedPrintable(string line, string expected)
    {
        // Only an encoding in quoted-printable makes "=" at the end of a line a soft line break, and its value is decoded once
        var calendar = VCalendar.Parse("BEGIN:VCALENDAR\r\n" + line + "\r\nEND:VCALENDAR\r\n").Single();
        Assert.Equal(expected, calendar.GetProperty("X-A")?.Value);
        var written = calendar.ToString();
        var copy = VCalendar.Parse(written).Single();
        Assert.Equal(expected, copy.GetProperty("X-A")?.Value);
        Assert.Equal(written, copy.ToString());
    }

    [Theory]
    [InlineData("A;B=\r\n =\r\n :b=\r\nc", "A;B==:b=")]
    [InlineData("A;ENCODING=QUOTED-\r\n PRINTABLE:b=\r\nc", "A:bc")]
    [InlineData("A;X=\":=\r\n =\";ENCODING=QUOTED-PRINTABLE:b=\r\nc", "A;X=\":==\":bc")]
    [InlineData("A;X=\":\r\n \";QUOTED-PRINTABLE:=\r\n:=\r\n:", "A;X=\":\":::")]
    public void ICalendar_ValueThatStartsAfterFoldedLines(string text, string expected)
    {
        var calendar = VCalendar.Parse("BEGIN:VCALENDAR\r\n" + text + "\r\nEND:VCALENDAR\r\n").Single();
        Assert.Equal(expected, calendar.Properties.FirstOrDefault(property => property.Name == "A")?.ToString() ?? "");
    }

    [Theory]
    [InlineData("VCARD")]
    [InlineData("VCALENDAR")]
    public void ContentLine_ManyFoldedLinesWithoutValue(string name)
    {
        // Each part of the line ends with "=", which is a soft line break only in a value: its start is searched once
        var text = "BEGIN:" + name + "\r\nA=\r\n" + string.Concat(Enumerable.Repeat(" =\r\n", 50_000)) + "END:" + name + "\r\n";
        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(1, name == "VCARD" ? VCard.Parse(text).Count : VCalendar.Parse(text).Count);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 100_000_000);
    }

    [Fact]
    public void ToMapiAppointmentBuilder_SeriesWithTheSameUid()
    {
        const string Occurrences = "BEGIN:VEVENT\r\nUID:a\r\nRECURRENCE-ID:20260102T080000Z\r\nDTSTART:20260102T100000Z\r\nSUMMARY:Utc\r\nEND:VEVENT\r\n"
            + "BEGIN:VEVENT\r\nUID:a\r\nRECURRENCE-ID;TZID=T:20260103T090000\r\nDTSTART:20260103T100000Z\r\nSUMMARY:Local\r\nSEQUENCE:2\r\nEND:VEVENT\r\n"
            + "BEGIN:VEVENT\r\nUID:a\r\nRECURRENCE-ID;VALUE=DATE:20260103\r\nDTSTART:20260103T110000Z\r\nSUMMARY:Date\r\nSEQUENCE:1\r\nEND:VEVENT\r\n"
            + "BEGIN:VEVENT\r\nUID:a\r\nRECURRENCE-ID;VALUE=DATE:20260104\r\nDTSTART:20260104T110000Z\r\nSUMMARY:Date\r\nEND:VEVENT\r\n";
        string[] series =
        [
            "DTSTART;TZID=T:20260101T090000", "DTSTART:20260101T080000Z", "DTSTART;TZID=U:20260101T080000", "DTSTART;TZID=T:20260101T100000",
            "DTSTART;VALUE=DATE:20260101", "DTSTART:20260101T090000", "DTSTART;TZID=T:20260101T090000",
        ];
        var timeZones = CreateFixedTimeZone("T", "+0100") + CreateFixedTimeZone("U", "+0000");
        var calendar = CreateCalendar(timeZones + string.Concat(series.Select(CreateSeries)) + Occurrences);
        for (var i = 0; i < 2; i++)
        {
            var actual = calendar.Events.Take(series.Length).Select(Describe).ToList();

            // Each series gives the same result as when it is alone in its calendar
            Assert.Equal(series.Select(start => Describe(CreateCalendar(timeZones + CreateSeries(start) + Occurrences).Events.First())), actual);
        }

        Assert.Equal("20260102:Utc 20260103:Local 20260104:Date", Describe(calendar.Events.First()));

        // The occurrences and the time zones can change after they are read
        calendar.Events.Last().Status = "CANCELLED";
        Assert.Equal("20260102:Utc 20260103:Local 20260104:-", Describe(calendar.Events.First()));
        calendar.Events.Last(ev => ev.Summary == "Date" && ev.Sequence == 1).SetValue("SEQUENCE", "3");
        Assert.Equal("20260102:Utc 20260103:Date 20260104:-", Describe(calendar.Events.First()));
        calendar.FindTimeZone("T")!.Components[0].GetProperty("TZOFFSETTO")!.Value = "+0200";
        Assert.Equal("20260103:Date 20260104:-", Describe(calendar.Events.First()));

        static string CreateSeries(string start) => "BEGIN:VEVENT\r\nUID:a\r\n" + start + "\r\nRRULE:FREQ=DAILY;COUNT=5\r\nEND:VEVENT\r\n";

        static string Describe(VEvent ev)
        {
            var pattern = ev.ToMapiAppointmentBuilder().Recurrence!;
            return string.Join(' ', pattern.DeletedInstanceDates.Select(date => date.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ":" + (pattern.Exceptions.FirstOrDefault(exception => exception.OriginalStartDate.Date == date)?.Subject ?? "-")));
        }
    }

    [Fact]
    public void ToMapiAppointmentBuilder_ManySeriesWithTheSameUid()
    {
        // The occurrences are read once for the 1,000 series
        var calendar = CreateCalendar(string.Concat(Enumerable.Repeat("BEGIN:VEVENT\r\nUID:a\r\nDTSTART:20260101T080000Z\r\nRRULE:FREQ=DAILY;COUNT=5\r\nEND:VEVENT\r\n", 1000))
            + string.Concat(Enumerable.Repeat("BEGIN:VEVENT\r\nUID:a\r\nRECURRENCE-ID:20260102T080000Z\r\nDTSTART:20260102T100000Z\r\nEND:VEVENT\r\n", 1000)));
        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.All(calendar.Events.Take(1000), ev => Assert.Single(ev.ToMapiAppointmentBuilder().Recurrence!.Exceptions));
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 100_000_000);
    }

    private static string CreateDailyTimeZone(int observances) => "BEGIN:VTIMEZONE\r\nTZID:T\r\n"
        + string.Concat(Enumerable.Repeat("BEGIN:STANDARD\r\nDTSTART:19990101T000000\r\nTZOFFSETFROM:+0100\r\nTZOFFSETTO:+0100\r\nRRULE:FREQ=DAILY\r\nEND:STANDARD\r\n", observances))
        + "END:VTIMEZONE\r\n";

    [Fact]
    public void VTimeZone_ManyDates()
    {
        // The onsets of the time zone are computed once: 30,000 dates with 9,863 onsets before them
        var dates = string.Concat(Enumerable.Repeat("EXDATE:20260102T080000Z\r\nRDATE:20260103T080000Z\r\nRDATE;TZID=U:20260104T080000\r\n", 10_000));
        var calendar = CreateCalendar("BEGIN:VEVENT\r\nDTSTART;TZID=T:20260101T090000\r\n" + dates + "END:VEVENT\r\n" + CreateFixedTimeZone("U", "+0000") + CreateDailyTimeZone(observances: 1));
        Assert.Equal([new DateTime(2026, 1, 1, 9, 0, 0), new DateTime(2026, 1, 3, 9, 0, 0), new DateTime(2026, 1, 4, 9, 0, 0)], calendar.Events.Single().GetOccurrences());
    }

    [Fact]
    public void VTimeZone_ManyObservances_Throws()
    {
        // The limit is on the onsets of all the observances
        var dates = string.Concat(Enumerable.Repeat("EXDATE:20260102T080000Z\r\n", 400));
        var calendar = CreateCalendar("METHOD:REQUEST\r\n" + CreateDailyTimeZone(observances: 40) + "BEGIN:VEVENT\r\nUID:a\r\nDTSTART;TZID=T:20260101T090000\r\n" + dates + "END:VEVENT\r\n");
        var ev = calendar.Events.Single();
        for (var i = 0; i < 1_000; i++)
        {
            Assert.Throws<NotSupportedException>(() => ev.GetOccurrences().Count());
            Assert.Throws<NotSupportedException>(() => ev.ToMapiAppointmentBuilder());
        }

        // A time with fewer onsets before it is supported, also after another one was rejected
        Assert.Equal(TimeSpan.FromHours(1), calendar.TimeZones.Single().GetUtcOffset(new DateTime(1999, 2, 1)));

        // The meeting of an email is not converted
        var message = EmailMessage.FromMime(MimeMessage.Load(Encoding.UTF8.GetBytes("Subject: Meeting\r\nMIME-Version: 1.0\r\nContent-Type: text/calendar; method=REQUEST; charset=utf-8\r\n\r\n" + calendar)));
        Assert.IsNotType<MapiMeetingMessageBuilder>(message.ToMapiBuilder());
    }

    [Fact]
    public void VTimeZone_AfterManyEvents()
    {
        var calendar = CreateCalendar(string.Concat(Enumerable.Repeat("BEGIN:VEVENT\r\nDTSTART;TZID=T:20260101T090000\r\nDTEND;TZID=Unknown:20260101T100000\r\nEND:VEVENT\r\n", 40_000)) + CreateFixedTimeZone("T", "+0100"));
        Assert.All(calendar.Events, ev =>
        {
            Assert.Equal(new DateTime(2026, 1, 1, 8, 0, 0, DateTimeKind.Utc), ev.Start!.Value.ToUtc(calendar));
            Assert.Null(ev.End!.Value.ToUtc(calendar));
        });
    }

    [Fact]
    public void VTimeZone_Changes()
    {
        var calendar = CreateCalendar(CreateFixedTimeZone("A", "+0100"));
        var timeZone = calendar.TimeZones.Single();
        var date = new DateTime(2026, 7, 1);
        Assert.Equal(TimeSpan.FromHours(1), timeZone.GetUtcOffset(date));
        Assert.Same(timeZone, calendar.FindTimeZone("A"));

        var standard = timeZone.Components[0];
        standard.SetValue("TZOFFSETTO", "+0200");
        Assert.Equal(TimeSpan.FromHours(2), timeZone.GetUtcOffset(date));

        var daylight = new CalendarComponent("DAYLIGHT");
        timeZone.Components.Add(daylight);
        Assert.Equal(TimeSpan.FromHours(2), timeZone.GetUtcOffset(date));
        daylight.SetValue("DTSTART", "20260601T000000");
        daylight.SetValue("TZOFFSETTO", "+0300");
        Assert.Equal(TimeSpan.FromHours(3), timeZone.GetUtcOffset(date));
        timeZone.Components.Remove(daylight);
        Assert.Equal(TimeSpan.FromHours(2), timeZone.GetUtcOffset(date));

        // A property that two time zones share
        var other = calendar.Add(new VTimeZone { Id = "B" });
        var shared = new CalendarComponent("STANDARD");
        shared.Properties.Add(standard.GetProperty("DTSTART")!);
        shared.Properties.Add(standard.GetProperty("TZOFFSETTO")!);
        other.Components.Add(shared);
        Assert.Equal(TimeSpan.FromHours(2), other.GetUtcOffset(date));
        standard.SetValue("TZOFFSETTO", "-0100");
        Assert.Equal(TimeSpan.FromHours(-1), other.GetUtcOffset(date));
        Assert.Equal(TimeSpan.FromHours(-1), timeZone.GetUtcOffset(date));

        Assert.Same(other, calendar.FindTimeZone("B"));
        other.Id = "C";
        Assert.Null(calendar.FindTimeZone("B"));
        Assert.Same(other, calendar.FindTimeZone("C"));
        calendar.Components.Remove(other);
        Assert.Null(calendar.FindTimeZone("C"));
        Assert.Same(timeZone, calendar.FindTimeZone("A"));
    }

    [Theory]
    [InlineData("FREQ=DAILY;FREQ=DAILY")]
    [InlineData("FREQ=DAILY;INTERVAL=1;INTERVAL=1")]
    [InlineData("FREQ=DAILY;COUNT=1;COUNT=1")]
    [InlineData("FREQ=DAILY;UNTIL=20260101;UNTIL=20260101")]
    [InlineData("FREQ=DAILY;WKST=MO;WKST=MO")]
    [InlineData("FREQ=DAILY;BYDAY=MO;BYDAY=MO")]
    [InlineData("FREQ=DAILY;BYMONTHDAY=1;BYMONTHDAY=1")]
    [InlineData("FREQ=DAILY;BYMONTH=1;bymonth=1")]
    [InlineData("FREQ=DAILY;BYDAY=MO;BYSETPOS=1;BYSETPOS=1")]
    [InlineData("FREQ=DAILY;BYHOUR=1;BYHOUR=1")]
    public void RecurrenceRule_RepeatedPart_Rejected(string rule)
    {
        Assert.Null(ParseRule(rule));
        Assert.NotNull(ParseRule(rule[..rule.LastIndexOf(';', StringComparison.Ordinal)]));
    }

    [Theory]
    [InlineData("FREQ=DAILY;COUNT=5;UNTIL=20260131T090000Z")]
    [InlineData("FREQ=DAILY;UNTIL=20260131;COUNT=5")]
    [InlineData("freq=daily;until=20260131;interval=2;count=5")]
    public void RecurrenceRule_CountAndUntil_Rejected(string rule)
    {
        Assert.Null(ParseRule(rule));
        Assert.NotNull(ParseRule(rule[..rule.LastIndexOf(';', StringComparison.Ordinal)]));

        // An event with a malformed rule has one occurrence
        Assert.Single(CreateEvent("DTSTART:20260101T090000Z\r\nRRULE:" + rule).GetOccurrences());
    }

    [Theory]
    [InlineData("9999-12-24T09:00:00", "FREQ=WEEKLY;COUNT=2", "9999-12-24,9999-12-31")]
    [InlineData("9999-12-24T09:00:00", "FREQ=WEEKLY;WKST=SU", "9999-12-24,9999-12-31")]
    [InlineData("9999-12-20T23:59:59", "FREQ=WEEKLY;BYDAY=MO,FR", "9999-12-20,9999-12-24,9999-12-27,9999-12-31")]
    [InlineData("9999-11-26T09:00:00", "FREQ=MONTHLY;BYDAY=-1FR;COUNT=2", "9999-11-26,9999-12-31")]
    [InlineData("9999-11-26T09:00:00", "FREQ=MONTHLY;BYDAY=-2FR", "9999-11-26,9999-12-24")]
    [InlineData("9999-11-05T09:00:00", "FREQ=MONTHLY;BYDAY=5FR", "9999-11-05,9999-12-31")]
    [InlineData("9998-12-25T09:00:00", "FREQ=YEARLY;BYDAY=-1FR", "9998-12-25,9999-12-31")]
    [InlineData("0001-01-01T00:00:00", "FREQ=WEEKLY;COUNT=3", "0001-01-01,0001-01-08,0001-01-15")]
    [InlineData("0001-01-01T00:00:00", "FREQ=WEEKLY;WKST=SU;COUNT=3", "0001-01-01,0001-01-08,0001-01-15")]
    [InlineData("0001-01-01T00:00:00", "FREQ=WEEKLY;WKST=TU;UNTIL=00010115", "0001-01-01,0001-01-08,0001-01-15")]
    [InlineData("0001-01-01T09:00:00", "FREQ=WEEKLY;WKST=SU;INTERVAL=2;COUNT=3", "0001-01-01,0001-01-15,0001-01-29")]
    [InlineData("0001-01-01T09:00:00", "FREQ=WEEKLY;WKST=SU;BYDAY=SU,MO;COUNT=4", "0001-01-01,0001-01-07,0001-01-08,0001-01-14")]
    public void RecurrenceRule_LimitsOfDateTime(string start, string rule, string expected)
    {
        var occurrences = GetOccurrences(rule, DateTime.Parse(start, CultureInfo.InvariantCulture));
        Assert.Equal(expected, string.Join(",", occurrences.Select(date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))));
        Assert.All(occurrences, date => Assert.Equal(start[11..], date.ToString("HH:mm:ss", CultureInfo.InvariantCulture)));
    }

    [Fact]
    public void RecurrenceRule_ManyRepeatedParts_Rejected()
    {
        Assert.Null(ParseRule("FREQ=DAILY" + string.Concat(Enumerable.Repeat(";BYMONTH=1", 200_000))));
        Assert.HasCount(200_001, ParseRule("FREQ=DAILY;BYMONTH=1" + string.Concat(Enumerable.Repeat(",1", 200_000)))!.ByMonths);
    }

    [Theory]
    [InlineData("RSCALE=CHINESE;FREQ=YEARLY;COUNT=3")]
    [InlineData("RSCALE=GREGORIAN;FREQ=MONTHLY;SKIP=FORWARD;COUNT=3")]
    [InlineData("FREQ=WEEKLY;BYMONTHDAY=13")]
    [InlineData("FREQ=DAILY;BYSETPOS=1")]
    [InlineData("FREQ=MONTHLY;BYYEARDAY=9")]
    [InlineData("FREQ=MONTHLY;BYWEEKNO=9")]
    [InlineData("FREQ=DAILY;UNKNOWN=1")]
    public void VEvent_GetOccurrences_UnsupportedRule_Throws(string rule)
    {
        // The event repeats: it must not look like an event with one occurrence
        Assert.Null(ParseRule(rule));
        Assert.Throws<NotSupportedException>(() => GetOccurrences(rule, new DateTime(2013, 2, 10)));
    }

    [Theory]
    [InlineData("FREQ=DAILY;BYHOUR=9,17;COUNT=4", "2026-01-01T09:00:00,2026-01-01T17:00:00,2026-01-02T09:00:00,2026-01-02T17:00:00")]
    [InlineData("FREQ=HOURLY;INTERVAL=5;COUNT=3", "2026-01-01T09:00:00,2026-01-01T14:00:00,2026-01-01T19:00:00")]
    [InlineData("FREQ=YEARLY;BYYEARDAY=32;COUNT=3", "2026-01-01T09:00:00,2026-02-01T09:00:00,2027-02-01T09:00:00")]
    [InlineData("FREQ=YEARLY;BYWEEKNO=20;BYDAY=MO;COUNT=3", "2026-01-01T09:00:00,2026-05-11T09:00:00,2027-05-17T09:00:00")]
    [InlineData(" FREQ=DAILY; INTERVAL = 2 ;BYDAY=TH, SA;COUNT=3 ", "2026-01-01T09:00:00,2026-01-03T09:00:00,2026-01-15T09:00:00")]
    [InlineData("FREQ=DAILY;UNTIL=20260102T235960z", "2026-01-01T09:00:00,2026-01-02T09:00:00")]
    [InlineData("FREQ=DAILY;COUNT=0", "2026-01-01T09:00:00")]
    public void VEvent_GetOccurrences_Rules(string rule, string expected)
    {
        var occurrences = GetOccurrences(rule, new DateTime(2026, 1, 1, 9, 0, 0));
        Assert.Equal(expected, string.Join(",", occurrences.Select(date => date.ToString("s", CultureInfo.InvariantCulture))));
    }

    [Fact]
    public void VEvent_GetOccurrences_TimesOfDate()
    {
        // [RFC 5545] 3.3.10: the times of the rule are ignored when the start is a date
        var start = new DateTime(2026, 1, 1);
        Assert.Equal([start, start.AddDays(1)], GetOccurrences("FREQ=DAILY;BYHOUR=9,17;BYMINUTE=30;COUNT=2", start, isDate: true));
        Assert.Throws<NotSupportedException>(() => GetOccurrences("FREQ=HOURLY;COUNT=2", start, isDate: true));
        Assert.Throws<NotSupportedException>(() => GetOccurrences("FREQ=DAILY;BYHOUR=9,17;BYSETPOS=1;COUNT=2", start, isDate: true));
    }

    [Theory]
    [InlineData(DateTimeKind.Unspecified)]
    [InlineData(DateTimeKind.Utc)]
    public void VEvent_GetOccurrences_KeepsKind(DateTimeKind kind)
    {
        // The result does not depend on the time zone of the system
        var occurrences = GetOccurrences("FREQ=DAILY;UNTIL=20260102T090000Z", new DateTime(2026, 1, 1, 9, 0, 0, kind));
        Assert.Equal([new DateTime(2026, 1, 1, 9, 0, 0), new DateTime(2026, 1, 2, 9, 0, 0)], occurrences);
        Assert.All(occurrences, date => Assert.Equal(kind, date.Kind));
    }

    [Fact]
    public void VTimeZone_ManyRulesWithoutOnset_Throws()
    {
        // Each rule is searched in 400 years: the time must not depend on the number of observances
        var timeZone = CreateCalendar("BEGIN:VTIMEZONE\r\nTZID:T\r\n"
            + string.Concat(Enumerable.Repeat("BEGIN:STANDARD\r\nDTSTART:19990101T000000\r\nTZOFFSETFROM:+0100\r\nTZOFFSETTO:+0100\r\nRRULE:FREQ=DAILY;BYMONTHDAY=29;BYMONTH=2;BYDAY=MO;INTERVAL=7\r\nEND:STANDARD\r\n", 10_000))
            + "END:VTIMEZONE\r\n").TimeZones.Single();
        Assert.Throws<NotSupportedException>(() => timeZone.GetUtcOffset(new DateTime(2026, 1, 1)));
        Assert.Equal(TimeSpan.FromHours(1), timeZone.GetUtcOffset(new DateTime(1998, 1, 1)));
    }

    [Fact]
    public void RecurrenceRule_DefaultScale()
    {
        Assert.Equal([new DateTime(2026, 1, 31), new DateTime(2026, 3, 31)], GetOccurrences("RSCALE=GREGORIAN;FREQ=MONTHLY;SKIP=OMIT;COUNT=2", new DateTime(2026, 1, 31)));
    }

    [Fact]
    public void CalendarDateTime_LeapSecond()
    {
        Assert.Equal(new CalendarDateTime(new DateTime(1997, 6, 30, 23, 59, 59, DateTimeKind.Utc)), CalendarDateTime.Parse("19970630T235960Z"));
        Assert.Equal(new CalendarDateTime(new DateTime(1997, 6, 30, 23, 59, 59), "Europe/Paris"), CalendarDateTime.Parse("19970630T235960", "Europe/Paris"));
        Assert.Null(CalendarDateTime.Parse("19970630T235961Z"));
        Assert.Null(CalendarDateTime.Parse("19970630T236060Z"));
    }

    [Fact]
    public void CalendarDateTime_Equality()
    {
        var value = new DateTime(2026, 1, 1, 9, 0, 0);
        var utc = new CalendarDateTime(DateTime.SpecifyKind(value, DateTimeKind.Utc));
        var floating = new CalendarDateTime(value);
        Assert.NotEqual(utc, floating);
        Assert.False(utc == floating);
        Assert.NotEqual(floating, new CalendarDateTime(value, "Europe/Paris"));
        Assert.NotEqual(new CalendarDateTime(value.Date), new CalendarDateTime(value.Date, isDate: true));
        Assert.Equal(utc, CalendarDateTime.Parse("20260101T090000Z"));
        Assert.Equal(utc.GetHashCode(), CalendarDateTime.Parse("20260101T090000Z")!.Value.GetHashCode());
        Assert.HasCount(2, new HashSet<CalendarDateTime> { utc, floating });
    }

    [Fact]
    public void VEvent_SetCategories_ReplacesAllProperties()
    {
        var ev = CreateCalendar("BEGIN:VEVENT\r\nCATEGORIES:A\r\nCATEGORIES;LANGUAGE=en:B\r\nEND:VEVENT\r\n").Events.Single();
        ev.SetCategories(["C", "D,E"]);
        Assert.Equal(["C", "D,E"], ev.Categories);
        Assert.Single(ev.GetProperties("CATEGORIES"));
        ev.SetCategories([]);
        Assert.Empty(ev.Categories);
    }

    [Fact]
    public void ContentLine_InvalidNames_Rejected()
    {
        Assert.Throws<ArgumentException>(() => new ContentLine("SUMMARY", "a") { Group = "g\r\nATTENDEE:mailto:x@example.com\r\nX" });
        Assert.Throws<ArgumentException>(() => new ContentLine("SUMMARY", "a") { Group = "g\r" });
        Assert.Throws<ArgumentException>(() => new ContentLine("X-A\r\nX-B", "a"));
        Assert.Throws<ArgumentException>(() => new ContentLine("X-A:b", "a"));
        Assert.Throws<ArgumentException>(() => new ContentLineParameter("X-A\nX-B", "a"));
        Assert.Throws<ArgumentException>(() => new ContentLineParameter("", "a"));
        Assert.Throws<ArgumentException>(() => new ContentLine("X-A", "a").SetParameter("X=Y", "a"));
        Assert.Throws<ArgumentException>(() => new CalendarComponent("X-A\r\nEND:X-A"));
        Assert.Throws<ArgumentException>(() => new VCardValue("a") { Group = "g\n" });
        Assert.Throws<ArgumentException>(() => new VCardAddress { Group = "g\n" });

        // The reader does not create such names
        var calendar = CreateCalendar("g\rh.X-A:1\r\nBEGIN:X-C\rD\r\nX-E:2\r\nEND:X-C\rD\r\n");
        Assert.Null(calendar.GetProperty("X-A"));
        Assert.Equal("X-C D", calendar.Components.Single().Name);
        Assert.Equal(calendar.ToString(), VCalendar.Parse(calendar.ToString()).Single().ToString());
    }

    [Theory]
    [InlineData("DTSTART:19960403T020000Z", "RDATE;VALUE=PERIOD:19960404T020000Z/19960404T040000Z,19960405T010000Z/PT3H", 1)]
    [InlineData("DTSTART;TZID=T:19960403T030000", "RDATE;VALUE=PERIOD;TZID=T:19960404T030000/19960404T050000,19960405T020000/PT3H", 2)]
    [InlineData("DTSTART;TZID=T:19960403T030000", "RDATE;VALUE=PERIOD:19960404T020000Z/19960404T040000Z,19960405T010000Z/PT3H", 2)]
    public void VEvent_RecurrenceDates_Periods(string start, string dates, int lastHour)
    {
        var ev = CreateCalendar(CreateFixedTimeZone("T", "+0100") + $"BEGIN:VEVENT\r\n{start}\r\n{dates}\r\nEND:VEVENT\r\n").Events.Single();
        Assert.HasCount(2, ev.RecurrenceDates);
        Assert.Equal([new DateTime(1996, 4, 3, lastHour + 1, 0, 0), new DateTime(1996, 4, 4, lastHour + 1, 0, 0), new DateTime(1996, 4, 5, lastHour, 0, 0)], ev.GetOccurrences());
    }

    private static T RoundTrip<T>(MapiMessageBuilder builder)
        where T : MapiMessage => Assert.IsAssignableTo<T>(MsgFile.Load(MsgFile.ToByteArray(builder)));

    private static VEvent CreateEvent(string properties) => CreateCalendar("BEGIN:VEVENT\r\nUID:a\r\n" + properties + "\r\nEND:VEVENT\r\n").Events.First();

    [Theory]
    [InlineData("20260101T090000Z", "FREQ=DAILY;INTERVAL=134217728")]
    [InlineData("20260101T090000Z", "FREQ=DAILY;INTERVAL=1500000")]
    [InlineData("20260101T090000Z", "FREQ=DAILY;INTERVAL=1000")]
    [InlineData("20260101T090000Z", "FREQ=DAILY;BYSETPOS=2")]
    [InlineData("20260101T090000Z", "FREQ=WEEKLY;BYDAY=MO,TU;BYSETPOS=1")]
    [InlineData("20260101T090000Z", "FREQ=MONTHLY;BYMONTHDAY=-1;BYSETPOS=2")]
    [InlineData("20260101T090000Z", "FREQ=WEEKLY;INTERVAL=100")]
    [InlineData("20260101T090000Z", "FREQ=MONTHLY;INTERVAL=100")]
    [InlineData("20260101T090000Z", "FREQ=YEARLY;INTERVAL=1073741824")]
    [InlineData("20260101T090000Z", "FREQ=YEARLY;INTERVAL=9")]
    [InlineData("20260302T090000Z", "FREQ=YEARLY;BYDAY=4SU")]
    [InlineData("20260302T090000Z", "FREQ=YEARLY;BYDAY=-1SU")]
    [InlineData("20260101T090000Z", "FREQ=YEARLY;BYDAY=-1SU")]
    [InlineData("20261201T090000Z", "FREQ=YEARLY;BYDAY=1SU")]
    [InlineData("20260302T090000Z", "FREQ=YEARLY;BYDAY=MO,TU;BYSETPOS=2")]
    [InlineData("20260302T090000Z", "FREQ=YEARLY;BYMONTHDAY=2")]
    [InlineData("20260331T090000Z", "FREQ=YEARLY;BYMONTHDAY=-1")]
    [InlineData("20240101T100000Z", "FREQ=MONTHLY;BYDAY=1MO,1TU;COUNT=4")]
    [InlineData("20240129T100000Z", "FREQ=MONTHLY;BYDAY=-1MO,-1FR")]
    [InlineData("20240101T100000Z", "FREQ=YEARLY;BYMONTH=1;BYDAY=1MO,1TU")]
    [InlineData("00010101T000000Z", "FREQ=WEEKLY;WKST=SU")]
    [InlineData("16001231T235959Z", "FREQ=DAILY")]
    [InlineData("45010101T000000Z", "FREQ=DAILY")]
    public void ToMapiAppointmentBuilder_RuleOutlookCannotRepresent_NoRecurrence(string start, string rule)
    {
        var builder = CreateEvent($"DTSTART:{start}\r\nRRULE:{rule}").ToMapiAppointmentBuilder();
        Assert.Null(builder.Recurrence);
        Assert.Equal(CalendarDateTime.Parse(start)!.Value.Value, builder.Start);
    }

    [Theory]
    [InlineData("20260112T090000Z", "FREQ=YEARLY;BYDAY=2MO;COUNT=4")]
    [InlineData("20260106T090000Z", "FREQ=YEARLY;BYDAY=MO,TU;BYSETPOS=2;COUNT=4")]
    [InlineData("20261227T090000Z", "FREQ=YEARLY;BYDAY=-1SU;COUNT=4")]
    [InlineData("20260322T090000Z", "FREQ=YEARLY;BYMONTH=3;BYDAY=4SU;COUNT=4")]
    [InlineData("20260302T090000Z", "FREQ=YEARLY;BYMONTH=3;BYMONTHDAY=2;COUNT=4")]
    [InlineData("20260331T090000Z", "FREQ=YEARLY;BYMONTH=3;BYMONTHDAY=-1;COUNT=4")]
    [InlineData("20240101T100000Z", "FREQ=MONTHLY;BYDAY=1MO,1MO;COUNT=4")]
    [InlineData("20240101T100000Z", "FREQ=MONTHLY;BYDAY=MO,TU;BYSETPOS=1;COUNT=4")]
    public void ToMapiAppointmentBuilder_NthDayAndYearlyRules_KeepOccurrences(string start, string rule)
    {
        // Without BYMONTH, the nth day of the week is the one of the year: Outlook has it only in January, or in December for the last one
        var ev = CreateEvent($"DTSTART:{start}\r\nRRULE:{rule}");
        var occurrences = ev.GetOccurrences().ToList();
        Assert.HasCount(4, occurrences);

        var copy = new VCalendar().AddAppointment(RoundTrip<MapiAppointment>(ev.ToMapiAppointmentBuilder()));
        Assert.Equal(occurrences, copy.GetOccurrences());
    }

    [Theory]
    [InlineData("20260101T090000Z", "FREQ=DAILY;INTERVAL=999", 999 * 1440)]
    [InlineData("20260101T090000Z", "FREQ=WEEKLY;INTERVAL=99", 99)]
    [InlineData("20260101T090000Z", "FREQ=MONTHLY;INTERVAL=99", 99)]
    [InlineData("20260101T090000Z", "FREQ=YEARLY;INTERVAL=8", 96)]
    [InlineData("16010101T000000Z", "FREQ=WEEKLY;WKST=SU", 1)]
    public void ToMapiAppointmentBuilder_IntervalLimits(string start, string rule, int period)
    {
        var recurrence = CreateEvent($"DTSTART:{start}\r\nRRULE:{rule}").ToMapiAppointmentBuilder().Recurrence!;
        Assert.Equal(period, recurrence.Period);
        Assert.True(recurrence.FirstDateTime >= 0);
    }

    [Theory]
    [InlineData("RRULE:FREQ=DAILY;COUNT=10\r\nRDATE:20260102T150000Z,20260103T150000Z,20260104T150000Z", "2026-01-10", 10, "")]
    [InlineData("RRULE:FREQ=DAILY;COUNT=5\r\nEXDATE:20260105T090000Z", "2026-01-05", 5, "2026-01-05")]
    [InlineData("RRULE:FREQ=DAILY;UNTIL=20260131T090000Z", "2026-01-31", 31, "")]
    [InlineData("RRULE:FREQ=DAILY;COUNT=5\r\nEXDATE:20260104T090000Z,20260102T090000Z,20260104T090000Z,20260301T090000Z", "2026-01-05", 5, "2026-01-02,2026-01-04")]
    [InlineData("RRULE:FREQ=DAILY;COUNT=5\r\nEXDATE:20260104T100000Z", "2026-01-05", 5, "")]
    [InlineData("RRULE:FREQ=DAILY\r\nEXDATE:20260103T090000Z,20260102T090000Z,20260102T100000Z", "4500-12-31", 10, "2026-01-02,2026-01-03")]
    [InlineData("RRULE:FREQ=DAILY;UNTIL=90000101T000000Z", "4500-12-31", 10, "")]
    [InlineData("RRULE:FREQ=YEARLY;COUNT=5000", "4500-12-31", 10, "")]
    public void ToMapiAppointmentBuilder_EndAndDeletedOccurrences(string properties, string endDate, int count, string deletedDates)
    {
        var builder = CreateEvent("DTSTART:20260101T090000Z\r\nDTEND:20260101T100000Z\r\n" + properties).ToMapiAppointmentBuilder();
        foreach (var recurrence in new[] { builder.Recurrence!, RoundTrip<MapiAppointment>(builder).GetRecurrence()! })
        {
            Assert.Equal(endDate, recurrence.EndDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            Assert.Equal(count, recurrence.OccurrenceCount);
            Assert.Equal(deletedDates, string.Join(",", recurrence.DeletedInstanceDates.Select(date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))));
            if (recurrence.EndType == MapiRecurrenceEndType.NeverEnd)
            {
                // [MS-OXOCAL] 2.2.1.44.1: 0x5AE980DF
                Assert.Equal(new DateTime(4500, 12, 31, 23, 59, 0), recurrence.EndDate);
            }
        }
    }

    [Fact]
    public void AddAppointment_MalformedValues()
    {
        static MapiAppointment Create(MapiRecurrencePattern pattern) => RoundTrip<MapiAppointment>(new MapiAppointmentBuilder
        {
            Start = new DateTime(2026, 1, 1, 9, 0, 0, DateTimeKind.Utc),
            End = new DateTime(2026, 1, 1, 10, 0, 0, DateTimeKind.Utc),
            Recurrence = pattern,
        });

        static MapiRecurrencePattern CreatePattern() => new() { Frequency = MapiRecurrenceFrequency.Daily, PatternType = MapiRecurrencePatternType.Day, Period = 1440, StartDate = new(2026, 1, 1) };

        foreach (var day in new[] { -1, 7 })
        {
            var pattern = CreatePattern();
            pattern.FirstDayOfWeek = (DayOfWeek)day;
            var calendar = new VCalendar();
            Assert.Throws<InvalidEmailDataException>(() => calendar.AddAppointment(Create(pattern)));
            Assert.Empty(calendar.Components);
        }

        foreach (var minutes in new[] { 4294967290L, 1440L })
        {
            var pattern = CreatePattern();
            pattern.EndDate = new(2030, 1, 1);
            pattern.EndType = MapiRecurrenceEndType.EndAfterDate;
            pattern.StartTimeOffset = TimeSpan.FromMinutes(minutes);
            var calendar = new VCalendar();
            Assert.Throws<InvalidEmailDataException>(() => calendar.AddAppointment(Create(pattern)));
            Assert.Empty(calendar.Components);
        }

        // The start of the pattern is not the one of the appointment: the times are in UTC
        var other = CreatePattern();
        other.StartDate = new(9700, 1, 1);
        other.DeletedInstanceDates.Add(new(1700, 1, 1));
        var ev = new VCalendar().AddAppointment(Create(other));
        Assert.Equal("20260101T090000Z", ev.Start.ToString());
        Assert.Equal("17000101T090000Z", ev.ExceptionDates.Single().ToString());

        var last = new DateTime(9999, 12, 31, 23, 0, 0, DateTimeKind.Utc);
        Assert.Equal("99991231", new VCalendar().AddTask(RoundTrip<MapiTask>(new MapiTaskBuilder { StartDate = last, DueDate = last })).Due.ToString());
        Assert.Equal(new DateOnly(9999, 12, 31), VCard.FromMapi(RoundTrip<MapiContact>(new MapiContactBuilder { DisplayName = "x", Birthday = last })).Birthday);
        Assert.Equal("99991231", new VCalendar().AddAppointment(RoundTrip<MapiAppointment>(new MapiAppointmentBuilder { IsAllDay = true, Start = last, End = last })).Start.ToString());
    }

    /// <summary>Returns a recurring appointment that starts at a local time, with the fixed offset or the time zone of Paris or Los Angeles in PidLidTimeZoneStruct.</summary>
    private static MapiAppointment CreateRecurringAppointment(DateTime localStart, int offsetInHours, MapiRecurrencePattern pattern, byte[]? timeZone = null)
    {
        pattern.StartDate = localStart.Date;
        pattern.StartTimeOffset = localStart.TimeOfDay;
        pattern.EndTimeOffset = localStart.TimeOfDay + TimeSpan.FromHours(1);
        var start = DateTime.SpecifyKind(localStart.AddHours(-offsetInHours), DateTimeKind.Utc);
        var builder = new MapiAppointmentBuilder { Subject = "Meeting", Start = start, End = start.AddHours(1), Recurrence = pattern };
        if (timeZone is not null)
        {
            builder.Properties.SetValue(Internals.NamedProperties.TimeZoneStruct, timeZone);
        }

        return RoundTrip<MapiAppointment>(builder);
    }

    // [MS-OXOCAL] 4.1.5: Pacific Standard Time
    private static byte[] PacificTimeZone => Convert.FromHexString("E001000000000000C4FFFFFF000000000B00000001000200000000000000000000000300000002000200000000000000");

    [Theory]
    [InlineData("Weekly", 2026, 1, 5, 17, 0, -8, "2026-01-06 01:00,2026-01-13 01:00,2026-01-20 01:00")]
    [InlineData("Weekly", 2026, 1, 5, 0, 30, 1, "2026-01-04 23:30,2026-01-11 23:30,2026-01-18 23:30")]
    [InlineData("Monthly", 2026, 1, 1, 0, 30, 1, "2025-12-31 23:30,2026-01-31 23:30,2026-02-28 23:30")]
    [InlineData("Monthly", 2026, 1, 1, 17, 0, -8, "2026-01-02 01:00,2026-02-02 01:00,2026-03-02 01:00")]
    [InlineData("MonthlyNth", 2026, 1, 12, 0, 30, 1, "2026-01-11 23:30,2026-02-08 23:30,2026-03-08 23:30")]
    [InlineData("MonthlyNth", 2026, 1, 12, 17, 0, -8, "2026-01-13 01:00,2026-02-10 01:00,2026-03-10 01:00")]
    [InlineData("Yearly", 2026, 3, 1, 0, 30, 1, "2026-02-28 23:30,2027-02-28 23:30,2028-02-29 23:30")]
    [InlineData("Yearly", 2026, 2, 28, 17, 0, -8, "2026-03-01 01:00,2027-03-01 01:00,2028-02-29 01:00")]
    public void AddAppointment_LocalDateDiffersFromUtcDate(string type, int year, int month, int day, int hour, int minute, int offset, string expected)
    {
        var pattern = new MapiRecurrencePattern
        {
            Frequency = type switch { "Weekly" => MapiRecurrenceFrequency.Weekly, "Yearly" => MapiRecurrenceFrequency.Yearly, _ => MapiRecurrenceFrequency.Monthly },
            PatternType = type switch { "Weekly" => MapiRecurrencePatternType.Week, "MonthlyNth" => MapiRecurrencePatternType.MonthNth, _ => MapiRecurrencePatternType.Month },
            Period = type == "Yearly" ? 12 : 1,
            DaysOfWeek = MapiDaysOfWeek.Monday,
            WeekOfMonth = 2,
            DayOfMonth = day,
            EndType = MapiRecurrenceEndType.EndAfterOccurrences,
            OccurrenceCount = 3,
        };

        var calendar = new VCalendar();
        var ev = calendar.AddAppointment(CreateRecurringAppointment(new DateTime(year, month, day, hour, minute, 0), offset, pattern));
        Assert.Equal(new DateTime(year, month, day, hour, minute, 0), ev.Start!.Value.Value);
        Assert.Equal(offset < 0 ? "UTC-08:00" : "UTC+01:00", ev.Start.Value.TimeZoneId);
        Assert.Equal(TimeSpan.FromHours(1), ev.End!.Value.Value - ev.Start.Value.Value);
        var read = VCalendar.Parse(calendar.ToString()).Single();
        Assert.Equal(expected, string.Join(",", read.Events.Single().GetOccurrences().Select(date => new CalendarDateTime(date, ev.Start.Value.TimeZoneId).ToUtc(read)!.Value.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture))));
    }

    [Fact]
    public void AddAppointment_TimeZone()
    {
        // From 17:00 to 18:00 in Los Angeles each Monday, across the change of March 8, 2026, with a deleted and a modified occurrence
        var pattern = new MapiRecurrencePattern { DaysOfWeek = MapiDaysOfWeek.Monday, EndType = MapiRecurrenceEndType.EndAfterDate, EndDate = new(2026, 3, 23) };
        pattern.DeletedInstanceDates.Add(new(2026, 3, 9));
        pattern.DeletedInstanceDates.Add(new(2026, 3, 16));
        pattern.ModifiedInstanceDates.Add(new(2026, 3, 17));
        pattern.Exceptions.Add(new MapiRecurrenceException { OriginalStartDate = new(2026, 3, 16, 17, 0, 0), StartDateTime = new(2026, 3, 17, 8, 0, 0), EndDateTime = new(2026, 3, 17, 9, 0, 0) });
        var appointment = CreateRecurringAppointment(new DateTime(2026, 3, 2, 17, 0, 0), -8, pattern, PacificTimeZone);
        var calendar = new VCalendar();
        var ev = calendar.AddAppointment(appointment);
        Assert.Equal("DTSTART;TZID=\"UTC-08:00\":20260302T170000", ev.GetProperty("DTSTART")!.ToString());
        Assert.Equal("DTEND;TZID=\"UTC-08:00\":20260302T180000", ev.GetProperty("DTEND")!.ToString());
        Assert.Equal("EXDATE;TZID=\"UTC-08:00\":20260309T170000", ev.GetProperty("EXDATE")!.ToString());
        Assert.Equal("FREQ=WEEKLY;UNTIL=20260324T000000Z;WKST=SU;BYDAY=MO", ev.GetProperty("RRULE")!.Value);
        Assert.Equal([new DateTime(2026, 3, 2, 17, 0, 0), new DateTime(2026, 3, 16, 17, 0, 0), new DateTime(2026, 3, 23, 17, 0, 0)], ev.GetOccurrences());
        Assert.Equal(new DateTime(2026, 3, 24, 0, 0, 0, DateTimeKind.Utc), new CalendarDateTime(new DateTime(2026, 3, 23, 17, 0, 0), "UTC-08:00").ToUtc(calendar));

        var occurrence = calendar.Events.Last();
        Assert.Equal("RECURRENCE-ID;TZID=\"UTC-08:00\":20260316T170000", occurrence.GetProperty("RECURRENCE-ID")!.ToString());
        Assert.Equal(new DateTime(2026, 3, 17, 15, 0, 0, DateTimeKind.Utc), occurrence.Start!.Value.ToUtc(calendar));

        // The same time zone is written once, and another one of the same name has another identifier
        calendar.AddAppointment(appointment);
        Assert.Single(calendar.TimeZones);
        var other = calendar.AddAppointment(CreateRecurringAppointment(new DateTime(2026, 3, 2, 17, 0, 0), -8, new MapiRecurrencePattern { DaysOfWeek = MapiDaysOfWeek.Monday }));
        Assert.HasCount(2, calendar.TimeZones);
        Assert.StartsWith("UTC-08:00 (", other.Start!.Value.TimeZoneId, StringComparison.Ordinal);
        calendar.AddAppointment(CreateRecurringAppointment(new DateTime(2026, 3, 2, 17, 0, 0), -8, new MapiRecurrencePattern { DaysOfWeek = MapiDaysOfWeek.Monday }));
        Assert.HasCount(2, calendar.TimeZones);
        Assert.Equal(new DateTime(2026, 3, 24, 1, 0, 0, DateTimeKind.Utc), new CalendarDateTime(new DateTime(2026, 3, 23, 17, 0, 0), other.Start.Value.TimeZoneId).ToUtc(calendar));
    }

    [Fact]
    public void AddAppointment_TimeZoneDefinition()
    {
        // [MS-OXOCAL] 4.1.4: the effective rule of the definition is the one of 2007, and PidLidTimeZoneStruct has priority
        var definition = Convert.FromHexString("0201300002001500500061006300690066006900630020005300740061006E0064006100720064002000540069006D006500020002013E000000D6070000000000000000000000000000E001000000000000C4FFFFFF00000A000000050002000000000000000000040000000100020000000000000002013E000200D7070000000000000000000000000000E001000000000000C4FFFFFF00000B0000000100020000000000000000000300000002000200000000000000");
        var builder = new MapiAppointmentBuilder
        {
            Start = new DateTime(2026, 3, 3, 1, 0, 0, DateTimeKind.Utc),
            End = new DateTime(2026, 3, 3, 2, 0, 0, DateTimeKind.Utc),
            Recurrence = new MapiRecurrencePattern { DaysOfWeek = MapiDaysOfWeek.Monday, StartDate = new(2026, 3, 2), StartTimeOffset = TimeSpan.FromHours(17), EndTimeOffset = TimeSpan.FromHours(18) },
        };

        builder.Properties.SetValue(Internals.NamedProperties.TimeZoneDefinitionRecur, definition);
        var calendar = new VCalendar();
        Assert.Equal("Pacific Standard Time", calendar.AddAppointment(RoundTrip<MapiAppointment>(builder)).Start!.Value.TimeZoneId);
        var timeZone = calendar.TimeZones.Single();
        Assert.Equal(["FREQ=YEARLY;BYMONTH=11;BYDAY=1SU", "FREQ=YEARLY;BYMONTH=3;BYDAY=2SU"], timeZone.Components.Select(component => component.GetProperty("RRULE")!.Value));
        Assert.Equal(["16011104T020000", "16010311T020000"], timeZone.Components.Select(component => component.GetProperty("DTSTART")!.Value));
        Assert.Equal(TimeSpan.FromHours(-8), timeZone.GetUtcOffset(new DateTime(2026, 3, 8, 1, 59, 0)));
        Assert.Equal(TimeSpan.FromHours(-7), timeZone.GetUtcOffset(new DateTime(2026, 3, 8, 3, 0, 0)));

        var fixedOffset = new byte[48];
        fixedOffset[0] = 0x3C;
        builder.Properties.SetValue(Internals.NamedProperties.TimeZoneStruct, fixedOffset);
        builder.Properties.SetValue(Internals.NamedProperties.TimeZoneDescription, "Description");
        calendar = new VCalendar();
        Assert.Equal("Description", calendar.AddAppointment(RoundTrip<MapiAppointment>(builder)).Start!.Value.TimeZoneId);
        Assert.Equal(TimeSpan.FromHours(-1), calendar.TimeZones.Single().GetUtcOffset(new DateTime(2026, 7, 1)));

        // Malformed values are ignored: the offset is the one of the first occurrence
        definition.AsSpan(definition.Length - 40).Fill(0xFF);
        builder.Properties.SetValue(Internals.NamedProperties.TimeZoneDefinitionRecur, definition);
        builder.Properties.SetValue(Internals.NamedProperties.TimeZoneStruct, new byte[47]);
        builder.Properties.SetValue(Internals.NamedProperties.TimeZoneDescription, null);
        calendar = new VCalendar();
        Assert.Equal("UTC-08:00", calendar.AddAppointment(RoundTrip<MapiAppointment>(builder)).Start!.Value.TimeZoneId);
    }

    [Fact]
    public void AddAppointment_PstAppointment_TimeZone()
    {
        // The time zone of an item written by Outlook: each Tuesday at 8:00 in Los Angeles, across the end of the daylight saving time
        using var file = PstFile.Open(Path.Combine(AppContext.BaseDirectory, "TestData", "Pst", "java-libpst-dist-list.pst"));
        var appointment = FindItems<MapiAppointment>(file.RootFolder).First(item => item.IsRecurring);
        var calendar = new VCalendar();
        var ev = calendar.AddAppointment(appointment);
        const string TimeZoneId = "(UTC-08:00) Pacific Time (US & Canada)";
        Assert.Equal(new CalendarDateTime(new DateTime(2016, 8, 2, 8, 0, 0), TimeZoneId), ev.Start);
        Assert.Equal(new CalendarDateTime(new DateTime(2016, 8, 2, 8, 30, 0), TimeZoneId), ev.End);
        Assert.Equal(new CalendarDateTime(new DateTime(2016, 8, 9, 8, 0, 0), TimeZoneId), Assert.Single(ev.ExceptionDates));
        Assert.Equal([new CalendarDateTime(new DateTime(2016, 8, 23, 8, 0, 0), TimeZoneId), new CalendarDateTime(new DateTime(2016, 8, 30, 8, 0, 0), TimeZoneId)], calendar.Events.Where(item => item.RecurrenceId is not null).Select(item => item.RecurrenceId!.Value));
        var occurrences = ev.GetOccurrences().Take(100).ToList();
        Assert.All(occurrences, date => Assert.Equal(new TimeSpan(8, 0, 0), date.TimeOfDay));
        Assert.Contains(new DateTime(2016, 11, 1, 8, 0, 0), occurrences);
        Assert.Equal(new DateTime(2016, 11, 1, 15, 0, 0, DateTimeKind.Utc), new CalendarDateTime(new DateTime(2016, 11, 1, 8, 0, 0), TimeZoneId).ToUtc(calendar));
        Assert.Contains(new DateTime(2016, 11, 8, 8, 0, 0), occurrences);
        Assert.Equal(new DateTime(2016, 11, 8, 16, 0, 0, DateTimeKind.Utc), new CalendarDateTime(new DateTime(2016, 11, 8, 8, 0, 0), TimeZoneId).ToUtc(calendar));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(-8)]
    [InlineData(13)]
    [InlineData(-12)]
    public void AddAppointment_AllDay_Until(int offset)
    {
        var pattern = new MapiRecurrencePattern { Frequency = MapiRecurrenceFrequency.Daily, PatternType = MapiRecurrencePatternType.Day, Period = 1440, StartDate = new(2026, 1, 1), EndTimeOffset = TimeSpan.FromDays(1), EndType = MapiRecurrenceEndType.EndAfterDate, EndDate = new(2026, 1, 5) };
        pattern.DeletedInstanceDates.Add(new(2026, 1, 3));
        var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddHours(-offset);
        var calendar = new VCalendar();
        var ev = calendar.AddAppointment(RoundTrip<MapiAppointment>(new MapiAppointmentBuilder { IsAllDay = true, Start = start, End = start.AddDays(1), Recurrence = pattern }));
        Assert.Equal("FREQ=DAILY;UNTIL=20260105;WKST=SU", ev.GetProperty("RRULE")!.Value);
        Assert.Equal(["DTSTART;VALUE=DATE:20260101", "DTEND;VALUE=DATE:20260102", "EXDATE;VALUE=DATE:20260103"], new[] { "DTSTART", "DTEND", "EXDATE" }.Select(name => ev.GetProperty(name)!.ToString()));
        Assert.Equal([1, 2, 4, 5], ev.GetOccurrences().Select(date => date.Day));
        Assert.Empty(calendar.TimeZones);
    }

    [Fact]
    public void AllDay_Until_RoundTrip()
    {
        var ev = CreateEvent("DTSTART;VALUE=DATE:20260101\r\nRRULE:FREQ=DAILY;UNTIL=20260105");
        var copy = new VCalendar().AddAppointment(RoundTrip<MapiAppointment>(ev.ToMapiAppointmentBuilder()));
        Assert.Equal("FREQ=DAILY;UNTIL=20260105", copy.GetProperty("RRULE")!.Value);
        Assert.Equal(ev.GetOccurrences(), copy.GetOccurrences());
        Assert.Equal("20260102", copy.End.ToString());
    }

    private static MapiAppointmentBuilder CreateSeries(MapiRecurrenceException exception)
    {
        var pattern = new MapiRecurrencePattern { Frequency = MapiRecurrenceFrequency.Daily, PatternType = MapiRecurrencePatternType.Day, Period = 1440, StartDate = new(2026, 1, 1), StartTimeOffset = TimeSpan.FromHours(9), EndTimeOffset = TimeSpan.FromHours(10), EndType = MapiRecurrenceEndType.EndAfterOccurrences, OccurrenceCount = 3, EndDate = new(2026, 1, 3) };
        pattern.DeletedInstanceDates.Add(new(2026, 1, 2));
        pattern.ModifiedInstanceDates.Add(new(2026, 1, 2));
        exception.OriginalStartDate = new(2026, 1, 2, 9, 0, 0);
        exception.StartDateTime = new(2026, 1, 2, 11, 0, 0);
        exception.EndDateTime = new(2026, 1, 2, 12, 0, 0);
        pattern.Exceptions.Add(exception);
        var builder = new MapiAppointmentBuilder
        {
            Subject = "Meeting", Body = "Agenda", Location = "Room 1", BusyStatus = MapiBusyStatus.Free, Categories = ["Team"], IsMeeting = true,
            SenderName = "Alice", SenderEmailAddress = "alice@example.com", SenderAddressType = "SMTP",
            Start = new DateTime(2026, 1, 1, 9, 0, 0, DateTimeKind.Utc), End = new DateTime(2026, 1, 1, 10, 0, 0, DateTimeKind.Utc),
            Reminder = TimeSpan.FromMinutes(30),
            Recurrence = pattern,
        };
        builder.Recipients.Add(new MapiRecipientBuilder("Bob", "bob@example.com", MapiRecipientType.To));
        return builder;
    }

    private static string? GetTrigger(VEvent ev) => ev.Components.SingleOrDefault(component => component.Name == "VALARM")?.GetProperty("TRIGGER")?.Value;

    [Fact]
    public void AddAppointment_ModifiedOccurrence_HasPropertiesOfSeries()
    {
        var calendar = new VCalendar();
        var master = calendar.AddAppointment(RoundTrip<MapiAppointment>(CreateSeries(new MapiRecurrenceException())));
        var occurrence = calendar.Events.Last();
        Assert.Equal("20260102T090000Z", occurrence.RecurrenceId.ToString());
        Assert.Equal("20260102T110000Z", occurrence.Start.ToString());
        Assert.Equal("20260102T120000Z", occurrence.End.ToString());
        Assert.Equal("Meeting", occurrence.Summary);
        Assert.Equal("Agenda", occurrence.Description);
        Assert.Equal("Room 1", occurrence.Location);
        Assert.Equal("TRANSPARENT", occurrence.Transparency);
        Assert.Equal(["Team"], occurrence.Categories);
        Assert.Equal(new CalendarAttendee("alice@example.com", "Alice"), occurrence.Organizer);
        Assert.Equal(master.Attendees, occurrence.Attendees);
        Assert.Equal("bob@example.com", Assert.Single(occurrence.Attendees).Address);
        Assert.Equal("-PT30M", GetTrigger(occurrence));
        Assert.Empty(occurrence.GetProperties("RRULE"));

        // The events do not share their properties
        occurrence.Description = "Other";
        Assert.Equal("Agenda", master.Description);
    }

    [Fact]
    public void AddAppointment_ModifiedOccurrence_Values()
    {
        static VEvent Convert(MapiRecurrenceException exception, bool reminder = true)
        {
            var builder = CreateSeries(exception);
            if (!reminder)
            {
                builder.Reminder = null;
            }

            var calendar = new VCalendar();
            calendar.AddAppointment(RoundTrip<MapiAppointment>(builder));
            return calendar.Events.Last();
        }

        Assert.Equal("OPAQUE", Convert(new MapiRecurrenceException { BusyStatus = MapiBusyStatus.Busy }).Transparency);
        Assert.Null(GetTrigger(Convert(new MapiRecurrenceException { ReminderSet = false })));
        Assert.Equal("-PT5M", GetTrigger(Convert(new MapiRecurrenceException { ReminderDelta = 5 })));
        Assert.Equal("-PT15M", GetTrigger(Convert(new MapiRecurrenceException { ReminderDelta = 0x5AE980E1 })));
        Assert.Null(GetTrigger(Convert(new MapiRecurrenceException(), reminder: false)));
        Assert.Equal("-PT5M", GetTrigger(Convert(new MapiRecurrenceException { ReminderDelta = 5, ReminderSet = true }, reminder: false)));
        Assert.Equal("Other", Convert(new MapiRecurrenceException { Subject = "Other" }).Summary);
        Assert.Equal("Room 2", Convert(new MapiRecurrenceException { Location = "Room 2" }).Location);
        var allDay = Convert(new MapiRecurrenceException { IsAllDay = true });
        Assert.Equal("20260102T090000Z", allDay.RecurrenceId.ToString());
        Assert.Equal("20260102", allDay.Start.ToString());
        Assert.Equal("20260103", allDay.End.ToString());
    }

    [Fact]
    public void ToMapiAppointmentBuilder_ModifiedOccurrences()
    {
        var calendar = CreateCalendar(ParisTimeZone + """
            METHOD:REQUEST
            BEGIN:VEVENT
            UID:a
            DTSTART;TZID=Europe/Paris:20260327T090000
            DTEND;TZID=Europe/Paris:20260327T100000
            RRULE:FREQ=DAILY;COUNT=6
            SUMMARY:Meeting
            LOCATION:Room 1
            EXDATE;TZID=Europe/Paris:20260331T090000
            END:VEVENT
            BEGIN:VEVENT
            UID:a
            RECURRENCE-ID:20260330T070000Z
            DTSTART:20260330T120000Z
            DTEND:20260330T130000Z
            SUMMARY:Moved
            LOCATION:Room 1
            TRANSP:TRANSPARENT
            END:VEVENT
            BEGIN:VEVENT
            UID:a
            RECURRENCE-ID;TZID=Europe/Paris:20260328T090000
            DTSTART;TZID=Europe/Paris:20260328T090000
            STATUS:CANCELLED
            END:VEVENT
            BEGIN:VEVENT
            UID:a
            RECURRENCE-ID;TZID=Europe/Paris:20260501T090000
            DTSTART;TZID=Europe/Paris:20260502T090000
            END:VEVENT
            BEGIN:VEVENT
            UID:b
            RECURRENCE-ID;TZID=Europe/Paris:20260329T090000
            DTSTART;TZID=Europe/Paris:20260329T100000
            END:VEVENT

            """.ReplaceLineEndings("\r\n"));
        foreach (var builder in new[] { calendar.Events.First().ToMapiAppointmentBuilder(), calendar.ToMapiMeetingMessageBuilder() })
        {
            var recurrence = RoundTrip<MapiAppointment>(builder).GetRecurrence()!;
            Assert.Equal([new DateTime(2026, 3, 28), new DateTime(2026, 3, 30), new DateTime(2026, 3, 31)], recurrence.DeletedInstanceDates);
            Assert.Equal([new DateTime(2026, 3, 30)], recurrence.ModifiedInstanceDates);
            var exception = Assert.Single(recurrence.Exceptions);
            Assert.Equal(new DateTime(2026, 3, 30, 9, 0, 0), exception.OriginalStartDate);
            Assert.Equal(new DateTime(2026, 3, 30, 14, 0, 0), exception.StartDateTime);
            Assert.Equal(new DateTime(2026, 3, 30, 15, 0, 0), exception.EndDateTime);
            Assert.Equal("Moved", exception.Subject);
            Assert.Null(exception.Location);
            Assert.Null(exception.IsAllDay);
            Assert.Null(exception.ReminderSet);
            Assert.Equal(MapiBusyStatus.Free, exception.BusyStatus);
            Assert.Equal(new DateTime(2026, 4, 1), recurrence.EndDate);
        }

        // And back to iCalendar
        var copy = new VCalendar();
        copy.AddAppointment(RoundTrip<MapiAppointment>(calendar.Events.First().ToMapiAppointmentBuilder()));
        var occurrence = Assert.Single(copy.Events, ev => ev.RecurrenceId is not null);
        Assert.Equal("RECURRENCE-ID;TZID=Europe/Paris:20260330T090000", occurrence.GetProperty("RECURRENCE-ID")!.ToString());
        Assert.Equal("DTSTART;TZID=Europe/Paris:20260330T140000", occurrence.GetProperty("DTSTART")!.ToString());
        Assert.Equal(new DateTime(2026, 3, 30, 12, 0, 0, DateTimeKind.Utc), occurrence.Start!.Value.ToUtc(copy));
        Assert.Equal("Moved", occurrence.Summary);
        Assert.Equal("TRANSPARENT", occurrence.Transparency);
    }

    [Fact]
    public void ToMapiAppointmentBuilder_CancelledOccurrenceWithoutStart()
    {
        // A cancellation needs only the identifier of the occurrence. An occurrence that is not cancelled needs a start.
        var calendar = CreateCalendar("BEGIN:VEVENT\r\nUID:a\r\nDTSTART:20260101T090000Z\r\nDTEND:20260101T100000Z\r\nRRULE:FREQ=DAILY;COUNT=4\r\nEND:VEVENT\r\n"
            + "BEGIN:VEVENT\r\nUID:a\r\nRECURRENCE-ID:20260102T090000Z\r\nSTATUS:CANCELLED\r\nEND:VEVENT\r\n"
            + "BEGIN:VEVENT\r\nUID:a\r\nRECURRENCE-ID:20260103T090000Z\r\nSUMMARY:Moved\r\nEND:VEVENT\r\n");
        var recurrence = RoundTrip<MapiAppointment>(calendar.Events.First().ToMapiAppointmentBuilder()).GetRecurrence()!;
        Assert.Equal([new DateTime(2026, 1, 2)], recurrence.DeletedInstanceDates);
        Assert.Empty(recurrence.Exceptions);
    }

    [Theory]
    [InlineData("20260329T013000", "20260329T043000", "20260329T043000")]
    [InlineData("20261025T013000", "20261025T043000", "20261025T043000")]
    [InlineData("20260329T040000", "20260329T050000", "20260329T050000")]
    // 45 minutes until the time that is repeated, whose local time is before the start
    [InlineData("20261025T003000Z", "20261025T011500Z", "20261025T031500")]
    public void ToMapiAppointmentBuilder_ModifiedOccurrence_OffsetChange(string start, string end, string expectedEnd)
    {
        static string Format(string name, string value) => value[^1] == 'Z' ? name + ":" + value : name + ";TZID=Europe/Paris:" + value;
        var date = start[..8];
        var calendar = CreateCalendar(ParisTimeZone + "BEGIN:VEVENT\r\nUID:a\r\nDTSTART;TZID=Europe/Paris:20260101T090000\r\nDTEND;TZID=Europe/Paris:20260101T100000\r\nRRULE:FREQ=DAILY;COUNT=365\r\nEND:VEVENT\r\n"
            + "BEGIN:VEVENT\r\nUID:a\r\nRECURRENCE-ID;TZID=Europe/Paris:" + date + "T090000\r\n" + Format("DTSTART", start) + "\r\n" + Format("DTEND", end) + "\r\nEND:VEVENT\r\n");
        var appointment = RoundTrip<MapiAppointment>(calendar.Events.First().ToMapiAppointmentBuilder());
        var exception = Assert.Single(appointment.GetRecurrence()!.Exceptions);
        Assert.Equal(DateTime.ParseExact(expectedEnd, "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture), exception.EndDateTime);

        var copy = new VCalendar();
        copy.AddAppointment(appointment);
        Assert.Equal("DTEND;TZID=Europe/Paris:" + expectedEnd, Assert.Single(copy.Events, ev => ev.RecurrenceId is not null).GetProperty("DTEND")!.ToString());
    }

    [Theory]
    [InlineData("TZID=Europe/Paris:20260328T120000", "P1D", "2026-03-29T10:00:00Z")]
    [InlineData("TZID=Europe/Paris:20261024T120000", "P1D", "2026-10-25T11:00:00Z")]
    [InlineData("TZID=Europe/Paris:20260325T120000", "P1W", "2026-04-01T10:00:00Z")]
    [InlineData("TZID=Europe/Paris:20261021T120000", "P1W", "2026-10-28T11:00:00Z")]
    [InlineData("TZID=Europe/Paris:20260328T120000", "PT24H", "2026-03-29T11:00:00Z")]
    [InlineData("TZID=Europe/Paris:20260328T120000", "P1DT1H", "2026-03-29T11:00:00Z")]
    // The days end at a time that the transition skips, and the exact time is added after them
    [InlineData("TZID=Europe/Paris:20260328T023000", "P1D", "2026-03-29T01:30:00Z")]
    [InlineData("TZID=Europe/Paris:20260328T013000", "P1DT1H", "2026-03-29T01:30:00Z")]
    [InlineData("TZID=Unknown:20260328T120000", "P1D", "2026-03-29T12:00:00Z")]
    [InlineData("VALUE=DATE-TIME:20260328T120000Z", "P1D", "2026-03-29T12:00:00Z")]
    [InlineData("VALUE=DATE:20260328", "P2D", "2026-03-30T00:00:00Z")]
    [InlineData("TZID=Europe/Paris:20260328T120000", "P1W1D", "2026-03-28T11:00:00Z")]
    public void ToMapiAppointmentBuilder_NominalDuration(string start, string duration, string expectedEnd)
    {
        var ev = CreateCalendar(ParisTimeZone + $"BEGIN:VEVENT\r\nDTSTART;{start}\r\nDURATION:{duration}\r\nEND:VEVENT\r\n").Events.Single();
        Assert.Equal(DateTime.Parse(expectedEnd, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal), ev.ToMapiAppointmentBuilder().End);
    }

    [Theory]
    [InlineData("DURATION:P1D", 24)]
    [InlineData("DURATION:PT24H", 24)]
    [InlineData("DURATION:P1DT1H", 25)]
    [InlineData("DTEND;TZID=Europe/Paris:20260329T120000", 23)]
    public void ToMapiAppointmentBuilder_NominalDuration_Series(string end, int expectedHours)
    {
        // The first occurrence crosses a transition, the other ones do not
        var ev = CreateCalendar(ParisTimeZone + $"BEGIN:VEVENT\r\nDTSTART;TZID=Europe/Paris:20260328T120000\r\n{end}\r\nRRULE:FREQ=WEEKLY\r\nEND:VEVENT\r\n").Events.Single();
        var pattern = ev.ToMapiAppointmentBuilder().Recurrence!;
        Assert.Equal(TimeSpan.FromHours(12), pattern.StartTimeOffset);
        Assert.Equal(TimeSpan.FromHours(12 + expectedHours), pattern.EndTimeOffset);
    }

    [Fact]
    public void ToMapiAppointmentBuilder_NominalDuration_ModifiedOccurrence()
    {
        var calendar = CreateCalendar(ParisTimeZone + "BEGIN:VEVENT\r\nUID:a\r\nDTSTART;TZID=Europe/Paris:20260320T090000\r\nDURATION:PT1H\r\nRRULE:FREQ=DAILY;COUNT=20\r\nEND:VEVENT\r\n"
            + "BEGIN:VEVENT\r\nUID:a\r\nRECURRENCE-ID;TZID=Europe/Paris:20260328T090000\r\nDTSTART;TZID=Europe/Paris:20260328T120000\r\nDURATION:P1D\r\nEND:VEVENT\r\n");
        var exception = Assert.Single(calendar.Events.First().ToMapiAppointmentBuilder().Recurrence!.Exceptions);
        Assert.Equal(new DateTime(2026, 3, 28, 12, 0, 0), exception.StartDateTime);
        Assert.Equal(new DateTime(2026, 3, 29, 12, 0, 0), exception.EndDateTime);
    }

    [Fact]
    public void ToMapiAppointmentBuilder_AdditionalDates_AreNotConverted()
    {
        var ev = CreateEvent("DTSTART:20260101T090000Z\r\nRDATE:20260105T090000Z,20260109T090000Z");
        Assert.HasCount(3, ev.GetOccurrences());
        Assert.Null(ev.ToMapiAppointmentBuilder().Recurrence);
    }

    private const string ParisTimeZone = "BEGIN:VTIMEZONE\r\nTZID:Europe/Paris\r\n"
        + "BEGIN:STANDARD\r\nDTSTART:20201025T030000\r\nTZOFFSETFROM:+0200\r\nTZOFFSETTO:+0100\r\nRRULE:FREQ=YEARLY;BYMONTH=10;BYDAY=-1SU\r\nEND:STANDARD\r\n"
        + "BEGIN:DAYLIGHT\r\nDTSTART:20200329T020000\r\nTZOFFSETFROM:+0100\r\nTZOFFSETTO:+0200\r\nRRULE:FREQ=YEARLY;BYMONTH=3;BYDAY=-1SU\r\nEND:DAYLIGHT\r\nEND:VTIMEZONE\r\n";

    private static string CreateTimeZone(string standardStart, string standardRule, string daylightStart, string daylightRule, string standardOffset, string daylightOffset) => "BEGIN:VTIMEZONE\r\nTZID:T\r\n"
        + $"BEGIN:STANDARD\r\nDTSTART:{standardStart}\r\nTZOFFSETFROM:{daylightOffset}\r\nTZOFFSETTO:{standardOffset}\r\n{standardRule}\r\nEND:STANDARD\r\n"
        + $"BEGIN:DAYLIGHT\r\nDTSTART:{daylightStart}\r\nTZOFFSETFROM:{standardOffset}\r\nTZOFFSETTO:{daylightOffset}\r\n{daylightRule}\r\nEND:DAYLIGHT\r\nEND:VTIMEZONE\r\n";

    public static TheoryData<string, string, string, string, string> TimeZones => new()
    {
        // Paris: the last Sunday of October at 3:00, and the last Sunday of March at 2:00
        { ParisTimeZone, "DTSTART;TZID=Europe/Paris:20260105T090000", "Europe/Paris", "C4FFFFFF00000000C4FFFFFF", "00000000 0A00000005000300000000000000 0000 00000300000005000200000000000000" },

        // Los Angeles, from the example of [MS-OXOCAL] 4.1.5
        { CreateTimeZone("20071104T020000", "RRULE:FREQ=YEARLY;BYMONTH=11;BYDAY=1SU", "20070311T020000", "RRULE:FREQ=YEARLY;BYMONTH=3;BYDAY=2SU", "-0800", "-0700"), "DTSTART;TZID=T:20260601T090000", "T", "E001000000000000C4FFFFFF", "00000000 0B00000001000200000000000000 0000 00000300000002000200000000000000" },

        // Sydney, in the southern hemisphere: the first Sunday of April at 3:00, and the first Sunday of October at 2:00
        { CreateTimeZone("20080406T030000", "RRULE:FREQ=YEARLY;BYMONTH=4;BYDAY=1SU", "20081005T020000", "RRULE:FREQ=YEARLY;BYMONTH=10;BYDAY=1SU", "+1000", "+1100"), "DTSTART;TZID=T:20260105T090000", "T", "A8FDFFFF00000000C4FFFFFF", "00000000 0400000001000300000000000000 0000 00000A00000001000200000000000000" },

        // The dates of the transitions, without a rule
        { CreateTimeZone("20261025T030000", "RDATE:20271031T030000,20281029T030000", "20260329T020000", "RDATE:20270328T020000,20280326T020000", "+0100", "+0200"), "DTSTART;TZID=T:20260105T090000", "T", "C4FFFFFF00000000C4FFFFFF", "00000000 0A00000005000300000000000000 0000 00000300000005000200000000000000" },

        // India, without daylight saving time
        { CreateFixedTimeZone("T", "+0530"), "DTSTART;TZID=T:20260105T090000", "T", "B6FEFFFF0000000000000000", "" },

        // The transitions are on a date, which Outlook cannot store: the offset of the start
        { CreateTimeZone("20200921T000000", "RRULE:FREQ=YEARLY", "20200322T000000", "RRULE:FREQ=YEARLY", "+0330", "+0430"), "DTSTART;TZID=T:20260105T090000", "T", "2EFFFFFF0000000000000000", "" },
        { CreateTimeZone("20200921T000000", "RRULE:FREQ=YEARLY", "20200322T000000", "RRULE:FREQ=YEARLY", "+0330", "+0430"), "DTSTART;TZID=T:20260705T090000", "T", "F2FEFFFF0000000000000000", "" },

        // A start in UTC, a date, a floating time, and a time zone that is not defined
        { ParisTimeZone, "DTSTART:20260105T090000Z", "UTC", "000000000000000000000000", "" },
        { ParisTimeZone, "DTSTART;VALUE=DATE:20260105", "UTC", "000000000000000000000000", "" },
        { ParisTimeZone, "DTSTART:20260105T090000", "UTC", "000000000000000000000000", "" },
        { ParisTimeZone, "DTSTART;TZID=Unknown:20260105T090000", "UTC", "000000000000000000000000", "" },
    };

    [Theory]
    [MemberData(nameof(TimeZones))]
    public void ToMapiAppointmentBuilder_TimeZone(string timeZone, string start, string name, string biases, string transitions)
    {
        var calendar = CreateCalendar(timeZone + $"BEGIN:VEVENT\r\nUID:a\r\n{start}\r\nDURATION:PT1H\r\nRRULE:FREQ=WEEKLY\r\nEND:VEVENT\r\n");
        var ev = calendar.Events.Single();
        var appointment = RoundTrip<MapiAppointment>(ev.ToMapiAppointmentBuilder());
        Assert.Equal(name, appointment.TimeZoneDescription);
        Assert.Equal(ev.Start!.Value.Value.TimeOfDay, appointment.GetRecurrence()!.StartTimeOffset);
        var value = Convert.ToHexString(appointment.Properties.GetBinary(Internals.NamedProperties.TimeZoneStruct.Name)!);
        Assert.HasCount(96, value);
        Assert.Equal(biases, value[..24]);

        // wStandardYear, stStandardDate, wDaylightYear, stDaylightDate
        Assert.Equal(ParseTransitions(transitions), value[24..]);

        // The occurrences do not change when the appointment is converted back, except when Outlook cannot store the time zone
        var copy = new VCalendar();
        var copyEvent = copy.AddAppointment(appointment);
        Assert.Equal(ev.GetOccurrences().Take(100).Select(date => date.Ticks), copyEvent.GetOccurrences().Take(100).Select(date => date.Ticks));
        if (transitions.Length > 0)
        {
            Assert.Equal(ev.GetOccurrences().Take(100).Select(date => new CalendarDateTime(date, ev.Start.Value.TimeZoneId).ToUtc(calendar)), copyEvent.GetOccurrences().Take(100).Select(date => new CalendarDateTime(date, copyEvent.Start!.Value.TimeZoneId).ToUtc(copy)));
        }

        static string ParseTransitions(string text)
        {
            text = text.Replace(" ", "", StringComparison.Ordinal);
            return text.Length == 0 ? new string('0', 72) : text;
        }
    }

    [Fact]
    public void ToMapiAppointmentBuilder_TimeZone_ChangeOfRules()
    {
        // The rules of the United States changed in 2007: an event of 2006 has the ones of its year
        var timeZone = "BEGIN:VTIMEZONE\r\nTZID:T\r\n"
            + "BEGIN:DAYLIGHT\r\nDTSTART:19870405T020000\r\nTZOFFSETFROM:-0800\r\nTZOFFSETTO:-0700\r\nRRULE:FREQ=YEARLY;BYMONTH=4;BYDAY=1SU;UNTIL=20060402T100000Z\r\nEND:DAYLIGHT\r\n"
            + "BEGIN:DAYLIGHT\r\nDTSTART:20070311T020000\r\nTZOFFSETFROM:-0800\r\nTZOFFSETTO:-0700\r\nRRULE:FREQ=YEARLY;BYMONTH=3;BYDAY=2SU\r\nEND:DAYLIGHT\r\n"
            + "BEGIN:STANDARD\r\nDTSTART:19671029T020000\r\nTZOFFSETFROM:-0700\r\nTZOFFSETTO:-0800\r\nRRULE:FREQ=YEARLY;BYMONTH=10;BYDAY=-1SU;UNTIL=20061029T090000Z\r\nEND:STANDARD\r\n"
            + "BEGIN:STANDARD\r\nDTSTART:20071104T020000\r\nTZOFFSETFROM:-0700\r\nTZOFFSETTO:-0800\r\nRRULE:FREQ=YEARLY;BYMONTH=11;BYDAY=1SU\r\nEND:STANDARD\r\nEND:VTIMEZONE\r\n";
        static string[] GetRules(string content)
        {
            var calendar = new VCalendar();
            calendar.AddAppointment(RoundTrip<MapiAppointment>(CreateCalendar(content).Events.Single().ToMapiAppointmentBuilder()));
            return [.. calendar.TimeZones.Single().Components.Select(component => component.GetProperty("RRULE")!.Value)];
        }

        Assert.Equal(["FREQ=YEARLY;BYMONTH=10;BYDAY=-1SU", "FREQ=YEARLY;BYMONTH=4;BYDAY=1SU"], GetRules(timeZone + "BEGIN:VEVENT\r\nDTSTART;TZID=T:20060102T090000\r\nRRULE:FREQ=WEEKLY\r\nEND:VEVENT\r\n"));
        Assert.Equal(["FREQ=YEARLY;BYMONTH=11;BYDAY=1SU", "FREQ=YEARLY;BYMONTH=3;BYDAY=2SU"], GetRules(timeZone + "BEGIN:VEVENT\r\nDTSTART;TZID=T:20260102T090000\r\nRRULE:FREQ=WEEKLY\r\nEND:VEVENT\r\n"));
    }

    [Theory]
    [InlineData("DUE;VALUE=DATE:20260105")]
    [InlineData("DUE:20260105T000000Z")]
    [InlineData("DUE:20260105T130000Z")]
    [InlineData("DUE:20260105T235959Z")]
    [InlineData("DUE:20260105T150000")]
    [InlineData("DUE;TZID=T:20260105T000000")]
    [InlineData("DUE;TZID=T:20260105T230000")]
    public void ToMapiTaskBuilder_DayOfLocalTime(string due)
    {
        var start = "DTSTART" + due["DUE".Length..];
        var calendar = CreateCalendar(CreateFixedTimeZone("T", "-0500") + $"BEGIN:VTODO\r\nUID:a\r\n{start}\r\n{due}\r\nEND:VTODO\r\n");
        var task = RoundTrip<MapiTask>(calendar.Todos.Single().ToMapiTaskBuilder());
        Assert.Equal(new DateTime(2026, 1, 5, 0, 0, 0, DateTimeKind.Utc), task.StartDate);
        Assert.Equal(new DateTime(2026, 1, 5, 0, 0, 0, DateTimeKind.Utc), task.DueDate);
        var copy = new VCalendar().AddTask(task);
        Assert.Equal("20260105", copy.Start.ToString());
        Assert.Equal("20260105", copy.Due.ToString());
    }

    [Theory]
    [InlineData("TRIGGER;VALUE=DATE-TIME:20260105T070000Z")]
    [InlineData("TRIGGER;VALUE=DATE-TIME;TZID=Europe/Paris:20260105T080000")]
    public void ToMapiAppointmentBuilder_AbsoluteReminder_StartInTimeZone(string trigger)
    {
        var ev = CreateCalendar(ParisTimeZone + $"BEGIN:VEVENT\r\nDTSTART;TZID=Europe/Paris:20260105T090000\r\nRRULE:FREQ=DAILY\r\nBEGIN:VALARM\r\n{trigger}\r\nEND:VALARM\r\nEND:VEVENT\r\n").Events.Single();
        Assert.Equal(TimeSpan.FromHours(1), ev.ToMapiAppointmentBuilder().Reminder);
    }

    [Fact]
    public void AddAppointment_DefaultReminder()
    {
        // [MS-OXCICAL]: a PidLidReminderDelta of 0x5AE980E1 is 15 minutes
        var ev = new VCalendar().AddAppointment(RoundTrip<MapiAppointment>(new MapiAppointmentBuilder { Start = new DateTime(2026, 1, 1, 9, 0, 0, DateTimeKind.Utc), Reminder = TimeSpan.FromMinutes(0x5AE980E1) }));
        Assert.Equal("-PT15M", GetTrigger(ev));
    }

    [Theory]
    [InlineData("TRIGGER:-PT15M", 15)]
    [InlineData("TRIGGER;RELATED=START:-PT15M", 15)]
    [InlineData("TRIGGER;RELATED=END:-PT15M", null)]
    [InlineData("TRIGGER;RELATED=END:-PT2H", 0)]
    [InlineData("TRIGGER;related=end:-PT3H", 60)]
    [InlineData("TRIGGER:PT15M", null)]
    [InlineData("TRIGGER;VALUE=DATE-TIME:20260101T080000Z", 60)]
    [InlineData("TRIGGER;VALUE=DATE-TIME;RELATED=END:20260101T080000Z", 60)]
    [InlineData("TRIGGER;VALUE=DATE-TIME:20260101T090000Z", 0)]
    [InlineData("TRIGGER;VALUE=DATE-TIME:20260101T090001Z", null)]
    [InlineData("TRIGGER;VALUE=DATE-TIME:20260101T080000", null)]
    [InlineData("TRIGGER;VALUE=DATE:20260101", null)]
    [InlineData("TRIGGER:invalid\r\nEND:VALARM\r\nBEGIN:VALARM\r\nTRIGGER;VALUE=DATE-TIME:20260101T083000Z", 30)]
    [InlineData("TRIGGER;VALUE=DATE-TIME:20260101T100000Z\r\nEND:VALARM\r\nBEGIN:VALARM\r\nTRIGGER:-PT5M", 5)]
    public void ToMapiAppointmentBuilder_Reminder(string trigger, int? expectedMinutes)
    {
        foreach (var end in new[] { "DTEND:20260101T110000Z", "DURATION:PT2H" })
        {
            var ev = CreateEvent($"DTSTART:20260101T090000Z\r\n{end}\r\nBEGIN:VALARM\r\nACTION:DISPLAY\r\n{trigger}\r\nEND:VALARM");
            Assert.Equal(expectedMinutes, ev.ToMapiAppointmentBuilder().Reminder?.TotalMinutes);
        }
    }

    [Theory]
    [InlineData(MapiRecurrencePatternType.Month, 31, "BYMONTHDAY=-1", "31,28,31,30")]
    [InlineData(MapiRecurrencePatternType.MonthEnd, 31, "BYMONTHDAY=-1", "31,28,31,30")]
    [InlineData(MapiRecurrencePatternType.Month, 30, "BYMONTHDAY=30", "30,30,30,30")]
    public void AddAppointment_LastDayOfMonth(MapiRecurrencePatternType type, int day, string expectedPart, string expectedDays)
    {
        var pattern = new MapiRecurrencePattern { Frequency = MapiRecurrenceFrequency.Monthly, PatternType = type, DayOfMonth = day };
        var ev = new VCalendar().AddAppointment(CreateRecurringAppointment(new DateTime(2026, 1, day, 9, 0, 0), 0, pattern));
        Assert.Equal($"FREQ=MONTHLY;WKST=SU;{expectedPart}", ev.GetProperty("RRULE")!.Value);
        Assert.Equal(expectedDays, string.Join(",", ev.GetOccurrences().Take(4).Select(date => date.Day.ToString(CultureInfo.InvariantCulture))));
    }

    [Theory]
    [InlineData(MapiRecurrenceFrequency.Monthly, 1)]
    [InlineData(MapiRecurrenceFrequency.Yearly, 12)]
    public void AddAppointment_NthDayWithoutDays(MapiRecurrenceFrequency frequency, int period)
    {
        // BYSETPOS needs the days it selects ([RFC 5545] 3.3.10)
        var start = new DateTime(2026, 1, 15, 9, 0, 0);
        var pattern = new MapiRecurrencePattern { Frequency = frequency, PatternType = MapiRecurrencePatternType.MonthNth, Period = period, WeekOfMonth = 2 };
        var ev = new VCalendar().AddAppointment(CreateRecurringAppointment(start, 0, pattern));
        Assert.Null(ev.GetProperty("RRULE"));
        Assert.Equal([start], ev.GetOccurrences());
    }

    [Fact]
    public void VCard_ToMapiContactBuilder_FirstValues()
    {
        static MapiContact Convert(string properties) => RoundTrip<MapiContact>(VCard.Parse("BEGIN:VCARD\r\nVERSION:3.0\r\nFN:Ann\r\n" + properties + "END:VCARD\r\n").Single().ToMapiContactBuilder());

        var contact = Convert("TEL;TYPE=pager:111\r\nTEL;TYPE=work,voice:222\r\nTEL;TYPE=work:223\r\nTEL;TYPE=home,fax:444\r\nTEL;TYPE=work,fax:333\r\nTEL;TYPE=work,fax:334\r\n"
            + "ADR;TYPE=work:;;Street 1;;;;\r\nADR;TYPE=work:;;Street 2;;;;\r\nADR;TYPE=home:;;Street 3;;;;\r\nADR;TYPE=home:;;Street 4;;;;\r\n");
        Assert.Equal("222", contact.BusinessTelephoneNumber);
        Assert.Equal("333", contact.BusinessFaxNumber);
        Assert.Equal("Street 1", contact.BusinessAddress.Street);
        Assert.Equal("Street 3", contact.HomeAddress.Street);

        contact = Convert("TEL;TYPE=pager:111\r\nTEL;TYPE=home,fax:444\r\nTEL;TYPE=home,fax:445\r\n");
        Assert.Null(contact.BusinessTelephoneNumber);
        Assert.Equal("444", contact.BusinessFaxNumber);
    }

    private static string FormatCard(VCardVersion version, params string[] lines) => "BEGIN:VCARD\r\nVERSION:" + version switch { VCardVersion.V21 => "2.1", VCardVersion.V30 => "3.0", _ => "4.0" } + "\r\n" + string.Concat(lines.Select(line => line + "\r\n")) + "END:VCARD\r\n";

    [Fact]
    public void VCard_GroupsAndRepeatedProperties_RoundTrip()
    {
        string[] lines =
        [
            "FN:Ann",
            "N:Lee;Ann;Philip,Paul;;",
            "item1.TEL;TYPE=cell:+1 555 0100",
            "ADR;TYPE=home:;;Street 1,Street 2;Paris;;75001;France",
            "item2.ORG;LANGUAGE=en:One;Sales;;Europe",
            "TITLE;LANGUAGE=en:CTO",
            "ROLE:Engineer",
            "BDAY;VALUE=date-time:1980-05-06T10:20:30-05:00",
            "NOTE:First",
            "UID;VALUE=uri:urn:uuid:1",
            "item1.X-ABLABEL:Private line",
            "ORG:Two;Support",
            "TITLE:Founder",
            "ROLE:Teacher",
            "NOTE:Second",
        ];
        var text = FormatCard(VCardVersion.V30, lines);
        var card = VCard.Parse(text).Single();
        Assert.Equal(text, card.ToString());
        Assert.Equal("One", card.Organization);
        Assert.Equal(["Sales", "Europe"], card.OrganizationUnits);
        Assert.Equal("CTO", card.Title);
        Assert.Equal("Engineer", card.Role);
        Assert.Equal("First", card.Note);
        Assert.Equal("Philip,Paul", card.AdditionalNames);
        Assert.Equal("item1", card.Phones.Single().Group);
        Assert.Equal(new DateOnly(1980, 5, 6), card.Birthday);

        // vCard 4.0 has only the basic format of the times
        Assert.Contains("\r\nBDAY:19800506T102030-0500\r\n", card.ToString(VCardVersion.V40), StringComparison.Ordinal);

        // The values that change are written from the members
        card.AdditionalNames = "Philip, Paul";
        card.OrganizationUnits.RemoveAt(1);
        card.Birthday = new DateOnly(1981, 5, 6);
        card.Addresses[0].Street = "a,b";
        card.Phones[0].Group = null;
        var changed = card.ToString();
        Assert.Contains("\r\nN:Lee;Ann;Philip\\, Paul;;\r\n", changed, StringComparison.Ordinal);
        Assert.Contains("\r\nitem2.ORG;LANGUAGE=en:One;Sales\r\n", changed, StringComparison.Ordinal);
        Assert.Contains("\r\nBDAY:1981-05-06\r\n", changed, StringComparison.Ordinal);
        Assert.Contains("\r\nADR;TYPE=home:;;a\\,b;Paris;;75001;France\r\n", changed, StringComparison.Ordinal);
        Assert.Contains("\r\nTEL;TYPE=cell:+1 555 0100\r\n", changed, StringComparison.Ordinal);
    }

    [Fact]
    public void VCard_Parameters_RoundTrip()
    {
        var text = FormatCard(VCardVersion.V40,
            "FN:Ann",
            "EMAIL;PREF=1;TYPE=work:first@example.com",
            "EMAIL;PREF=2;TYPE=home:second@example.com",
            "TEL;TYPE=home;VALUE=uri:tel:+33-01-23-45-67",
            "ADR;TYPE=home;GEO=\"geo:12.3,45.6\";LABEL=\"1 Rue, Paris\":;;1 Rue;Paris;;;",
            "item1.URL;PREF=50;MEDIATYPE=text/html:https://example.com");
        var card = VCard.Parse(text).Single();
        Assert.Equal(text, card.ToString());
        Assert.All(card.Emails, email => Assert.True(email.HasType("pref")));
        Assert.Empty(card.Emails[0].Parameters);
        Assert.Equal("PREF=2", Assert.Single(card.Emails[1].Parameters).ToString());
        Assert.Equal(["GEO", "LABEL"], card.Addresses.Single().Parameters.Select(parameter => parameter.Name));

        // The order of preference is also kept in the other versions, which have no URI of a telephone
        var expected = text.Replace("TEL;TYPE=home;VALUE=uri:tel:", "TEL;TYPE=home:", StringComparison.Ordinal);
        foreach (var version in new[] { VCardVersion.V21, VCardVersion.V30 })
        {
            Assert.Equal(expected, VCard.Parse(card.ToString(version)).Single().ToString(VCardVersion.V40).Replace("internet,", "", StringComparison.Ordinal).Replace(",internet", "", StringComparison.Ordinal));
        }

        card.Emails[1].Types.Remove("pref");
        Assert.Contains("\r\nEMAIL;TYPE=home:second@example.com\r\n", card.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void VCard_Uris_AreNotEscaped()
    {
        var text = FormatCard(VCardVersion.V40,
            "FN:Ann",
            "TEL;VALUE=uri:tel:+1555;ext=42",
            "TEL:1,2;3",
            "URL:https://example.com/a,b;c",
            "URL;VALUE=text:a\\,b",
            "UID;VALUE=uri:https://example.com/a,b");
        var card = VCard.Parse(text).Single();
        Assert.Equal(text.Replace("TEL:1,2;3", "TEL:1\\,2\\;3", StringComparison.Ordinal), card.ToString());
        Assert.Equal("a,b", card.Urls[1].Value);
        Assert.Contains("\r\nURL:https://example.com/a,b;c\r\n", card.ToString(VCardVersion.V30), StringComparison.Ordinal);
        Assert.Contains("\r\nURL:https://example.com/a,b;c\r\n", card.ToString(VCardVersion.V21), StringComparison.Ordinal);

        // The URLs that other writers, and the previous versions of this one, escape as texts
        card = VCard.Parse(FormatCard(VCardVersion.V30, "FN:Ann", "URL:https://example.com/a\\,b")).Single();
        Assert.Equal("https://example.com/a,b", card.Urls.Single().Value);

        // The values that are not valid URIs are read back too, and a line break does not end the line
        foreach (var version in Enum.GetValues<VCardVersion>())
        {
            card.Urls[0].Value = "https://example.com/\\n\\,\r\nNOTE:injected\\";
            var copy = VCard.Parse(card.ToString(version)).Single();
            Assert.Equal("https://example.com/\\n\\,\nNOTE:injected\\", copy.Urls.Single().Value);
            Assert.Null(copy.Note);
        }
    }

    [Theory]
    [InlineData("BDAY;VALUE=date:1980-05-06", "BDAY;VALUE=date:1981-05-06")]
    [InlineData("item1.BDAY;X-A=1;VALUE=DATE-TIME:1980-05-06T10:20:30Z", "item1.BDAY;X-A=1:1981-05-06")]
    public void VCard_ChangedBirthday_HasTheTypeOfADate(string line, string expected)
    {
        var text = FormatCard(VCardVersion.V30, "FN:Ann", "N:Lee;Ann;;;", line);
        var card = VCard.Parse(text).Single();
        Assert.Equal(text, card.ToString());
        card.Birthday = new DateOnly(1981, 5, 6);
        Assert.Equal(FormatCard(VCardVersion.V30, "FN:Ann", "N:Lee;Ann;;;", expected), card.ToString());
    }

    [Theory]
    [InlineData("BDAY;VALUE=text:20260101")]
    [InlineData("BDAY;VALUE=TEXT;X-A=1:2026-01-01")]
    [InlineData("BDAY;VALUE=uri:20260101")]
    public void VCard_BirthdayThatIsNotADate_IsAnOtherProperty(string line)
    {
        var text = FormatCard(VCardVersion.V40, "FN:Ann", line);
        var card = VCard.Parse(text).Single();
        Assert.Null(card.Birthday);
        Assert.Equal("BDAY", Assert.Single(card.OtherProperties).Name);
        Assert.Equal(text, card.ToString());
    }

    [Theory]
    [InlineData("BDAY:20260101")]
    [InlineData("BDAY;VALUE=date:20260101")]
    [InlineData("BDAY;VALUE=Date-And-Or-Time:20260101")]
    [InlineData("BDAY;VALUE=date-and-or-time:20260101T10")]
    [InlineData("BDAY;VALUE=date-time:20260101T102030Z")]
    public void VCard_Birthday_KeepsItsTypeInTheSameVersion(string line)
    {
        var text = FormatCard(VCardVersion.V40, "FN:Ann", line);
        var card = VCard.Parse(text).Single();
        Assert.Equal(new DateOnly(2026, 1, 1), card.Birthday);
        Assert.Equal(text, card.ToString());
    }

    [Theory]
    [InlineData(VCardVersion.V40, "BDAY;VALUE=date-and-or-time:20000102T120000Z", VCardVersion.V30, "BDAY;VALUE=date-time:2000-01-02T12:00:00Z")]
    [InlineData(VCardVersion.V40, "BDAY:20000102T120000Z", VCardVersion.V30, "BDAY;VALUE=date-time:2000-01-02T12:00:00Z")]
    [InlineData(VCardVersion.V40, "BDAY:20000102T120000Z", VCardVersion.V21, "BDAY;VALUE=date-time:2000-01-02T12:00:00Z")]
    [InlineData(VCardVersion.V40, "BDAY:20000102T12Z", VCardVersion.V30, "BDAY;VALUE=date-time:2000-01-02T12:00:00Z")]
    [InlineData(VCardVersion.V40, "BDAY:20000102T1234", VCardVersion.V30, "BDAY;VALUE=date-time:2000-01-02T12:34:00")]
    [InlineData(VCardVersion.V40, "BDAY:20000102T123456-05", VCardVersion.V30, "BDAY;VALUE=date-time:2000-01-02T12:34:56-05:00")]
    [InlineData(VCardVersion.V40, "BDAY:20000102T123456+0530", VCardVersion.V30, "BDAY;VALUE=date-time:2000-01-02T12:34:56+05:30")]
    [InlineData(VCardVersion.V40, "BDAY:20000102Tnoon", VCardVersion.V30, "BDAY;VALUE=date-time:2000-01-02Tnoon")]
    [InlineData(VCardVersion.V40, "item1.BDAY;VALUE=date-and-or-time;X-A=1:20000102", VCardVersion.V30, "item1.BDAY;X-A=1:2000-01-02")]
    [InlineData(VCardVersion.V30, "BDAY;VALUE=date:2000-01-02", VCardVersion.V40, "BDAY:20000102")]
    [InlineData(VCardVersion.V30, "BDAY;VALUE=date-time:2000-01-02T12:00:00.5Z", VCardVersion.V21, "BDAY;VALUE=date-time:2000-01-02T12:00:00.5Z")]
    [InlineData(VCardVersion.V21, "BDAY:20000102T120000Z", VCardVersion.V40, "BDAY:20000102T120000Z")]
    [InlineData(VCardVersion.V30, "BDAY:20000102T120000Z", VCardVersion.V30, "BDAY:2000-01-02T12:00:00Z")]
    public void VCard_Birthday_HasTheTypeOfTheVersion(VCardVersion version, string line, VCardVersion targetVersion, string expected)
    {
        var card = VCard.Parse(FormatCard(version, "FN:Ann", "N:Lee;Ann;;;", line)).Single();
        Assert.Equal(FormatCard(targetVersion, "FN:Ann", "N:Lee;Ann;;;", expected), card.ToString(targetVersion));
    }

    [Theory]
    [InlineData(VCardVersion.V30, "UID:internal-42", VCardVersion.V40, "UID;VALUE=text:internal-42")]
    [InlineData(VCardVersion.V30, "UID:a\\,b", VCardVersion.V40, "UID;VALUE=text:a\\,b")]
    [InlineData(VCardVersion.V30, "UID:folder/a:b", VCardVersion.V40, "UID;VALUE=text:folder/a:b")]
    [InlineData(VCardVersion.V21, "UID:1:2", VCardVersion.V40, "UID;VALUE=text:1:2")]
    [InlineData(VCardVersion.V30, "UID:urn:uuid:4fbe8971-0bc3-424c-9c26-36c3e1eff6b1", VCardVersion.V40, "UID:urn:uuid:4fbe8971-0bc3-424c-9c26-36c3e1eff6b1")]
    [InlineData(VCardVersion.V30, "UID:https://example.com/a\\,b", VCardVersion.V40, "UID:https://example.com/a,b")]
    [InlineData(VCardVersion.V40, "UID:internal-42", VCardVersion.V40, "UID:internal-42")]
    [InlineData(VCardVersion.V40, "UID:a\\,b", VCardVersion.V40, "UID:a\\,b")]
    [InlineData(VCardVersion.V40, "UID:internal-42", VCardVersion.V30, "UID:internal-42")]
    [InlineData(VCardVersion.V40, "UID;VALUE=text:internal-42", VCardVersion.V30, "UID:internal-42")]
    [InlineData(VCardVersion.V40, "UID;VALUE=text:internal-42", VCardVersion.V21, "UID:internal-42")]
    [InlineData(VCardVersion.V40, "UID;VALUE=uri;X-A=1:https://example.com/a,b", VCardVersion.V30, "UID;X-A=1:https://example.com/a\\,b")]
    [InlineData(VCardVersion.V30, "UID;VALUE=uri:urn:uuid:1", VCardVersion.V30, "UID;VALUE=uri:urn:uuid:1")]
    public void VCard_Uid_HasTheTypeOfTheVersion(VCardVersion version, string line, VCardVersion targetVersion, string expected)
    {
        var card = VCard.Parse(FormatCard(version, "FN:Ann", "N:Lee;Ann;;;", line)).Single();
        Assert.Equal(FormatCard(targetVersion, "FN:Ann", "N:Lee;Ann;;;", expected), card.ToString(targetVersion));
    }

    [Fact]
    public void VCard_ChangedUid_HasItsType()
    {
        var card = new VCard { FormattedName = "Ann", Uid = "internal-42" };
        Assert.Equal(FormatCard(VCardVersion.V40, "FN:Ann", "UID;VALUE=text:internal-42"), card.ToString());
        card.Uid = "urn:uuid:1";
        Assert.Equal(FormatCard(VCardVersion.V40, "FN:Ann", "UID:urn:uuid:1"), card.ToString());

        card = VCard.Parse(FormatCard(VCardVersion.V40, "FN:Ann", "UID:internal-42")).Single();
        card.Uid = "internal-43";
        Assert.Equal(FormatCard(VCardVersion.V40, "FN:Ann", "UID;VALUE=text:internal-43"), card.ToString());

        // The type that was read is the one of the previous identifier
        card = VCard.Parse(FormatCard(VCardVersion.V40, "FN:Ann", "UID;VALUE=uri:urn:uuid:1")).Single();
        card.Uid = "internal-42";
        Assert.Equal(FormatCard(VCardVersion.V40, "FN:Ann", "UID;VALUE=text:internal-42"), card.ToString());
    }

    [Theory]
    [InlineData(new[] { "EMAIL;PREF=2:next@example.com", "EMAIL;PREF=1:first@example.com", "EMAIL:last@example.com" }, new[] { "EMAIL;PREF=2:next@example.com", "EMAIL;TYPE=pref:first@example.com", "EMAIL:last@example.com" }, "first@example.com,next@example.com,last@example.com")]
    [InlineData(new[] { "EMAIL;TYPE=home:a@example.com", "EMAIL;PREF=30;TYPE=work:b@example.com", "EMAIL;PREF=20;TYPE=work:c@example.com", "EMAIL;PREF=20:d@example.com" }, new[] { "EMAIL;TYPE=home:a@example.com", "EMAIL;PREF=30;TYPE=work:b@example.com", "EMAIL;PREF=20;TYPE=pref,work:c@example.com", "EMAIL;PREF=20;TYPE=pref:d@example.com" }, "c@example.com,d@example.com,b@example.com")]
    [InlineData(new[] { "EMAIL:a@example.com", "EMAIL;PREF=50:b@example.com" }, new[] { "EMAIL:a@example.com", "EMAIL;PREF=50;TYPE=pref:b@example.com" }, "b@example.com,a@example.com,")]
    [InlineData(new[] { "EMAIL:a@example.com", "EMAIL;PREF=0:b@example.com", "EMAIL;PREF=99:c@example.com" }, new[] { "EMAIL:a@example.com", "EMAIL;PREF=0:b@example.com", "EMAIL;PREF=99;TYPE=pref:c@example.com" }, "c@example.com,b@example.com,a@example.com")]
    [InlineData(new[] { "EMAIL;PREF=first:a@example.com", "EMAIL;PREF=101:b@example.com" }, new[] { "EMAIL;PREF=first;TYPE=pref:a@example.com", "EMAIL;PREF=101;TYPE=pref:b@example.com" }, "a@example.com,b@example.com,")]
    public void VCard_Preferences_InTheOtherVersions(string[] lines, string[] expected, string outlookAddresses)
    {
        var text = FormatCard(VCardVersion.V40, ["FN:Ann", "N:Lee;Ann;;;", .. lines]);
        var card = VCard.Parse(text).Single();
        Assert.Equal(text, card.ToString());
        Assert.Equal(FormatCard(VCardVersion.V30, ["FN:Ann", "N:Lee;Ann;;;", .. expected]), card.ToString(VCardVersion.V30));

        // vCard 2.1 writes the types without a name, and a rank is not a type
        var card21 = card.ToString(VCardVersion.V21).Split("\r\n").Where(line => line.StartsWith("EMAIL", StringComparison.Ordinal));
        Assert.Equal(expected.Select(line => line.Contains("TYPE=", StringComparison.Ordinal) && line.Contains("pref", StringComparison.Ordinal)), card21.Select(line => line.Split(':')[0].Split(';').Contains("PREF")));
        foreach (var version in new[] { VCardVersion.V21, VCardVersion.V30 })
        {
            Assert.Equal(card.Emails.Select(email => email.HasType("pref")), VCard.Parse(card.ToString(version)).Single().Emails.Select(email => email.HasType("pref")));
        }

        var contact = card.ToMapiContactBuilder();
        Assert.Equal(outlookAddresses, contact.Email1Address + "," + contact.Email2Address + "," + contact.Email3Address);
    }

    [Theory]
    [InlineData("tel:+12015550123", "+12015550123")]
    [InlineData("TEL:+1-201-555-0123", "+1-201-555-0123")]
    [InlineData("tel:+1-201-555-0123;ext=42", "+1-201-555-0123 ext. 42")]
    [InlineData("tel:0123;phone-context=a.com;EXT=4%2C2;a=b", "0123 ext. 4,2")]
    [InlineData("tel:+1%20201%3B5", "+1 201;5")]
    [InlineData("tel:0123;ext=", "0123")]
    public void VCard_TelephoneUris_AreNumbersInTheOtherVersions(string uri, string number)
    {
        var text = FormatCard(VCardVersion.V40, "FN:Ann", "TEL;TYPE=work;VALUE=uri;X-A=1:" + uri);
        var card = VCard.Parse(text).Single();
        Assert.Equal(text, card.ToString());
        foreach (var version in new[] { VCardVersion.V21, VCardVersion.V30 })
        {
            var written = card.ToString(version);
            Assert.DoesNotContain("VALUE", written, StringComparison.Ordinal);
            var phone = VCard.Parse(written).Single().Phones.Single();
            Assert.Equal(number, phone.Value);
            Assert.Equal(["work"], phone.Types);
            Assert.Equal("X-A=1", Assert.Single(phone.Parameters).ToString());
        }

        Assert.Equal(number, card.ToMapiContactBuilder().BusinessTelephoneNumber);
    }

    [Theory]
    [InlineData("TEL;VALUE=uri:sip:ann@example.com")]
    [InlineData("TEL;VALUE=uri:tel:")]
    [InlineData("TEL;VALUE=uri:tel:;ext=42")]
    [InlineData("TEL:tel:+12015550123")]
    public void VCard_OtherTelephones_AreNotConverted(string line)
    {
        var card = VCard.Parse(FormatCard(VCardVersion.V40, "FN:Ann", "N:Lee;Ann;;;", line)).Single();
        Assert.Equal(FormatCard(VCardVersion.V30, "FN:Ann", "N:Lee;Ann;;;", line), card.ToString(VCardVersion.V30));
        Assert.Equal(card.Phones.Single().Value, card.ToMapiContactBuilder().BusinessTelephoneNumber);
    }

    [Fact]
    public void VCard_TelephoneUri_IsKeptInTheVersionOfTheCard()
    {
        var text = FormatCard(VCardVersion.V30, "FN:Ann", "N:Lee;Ann;;;", "TEL;TYPE=fax;VALUE=uri:tel:+12015550123");
        var card = VCard.Parse(text).Single();
        Assert.Equal(text, card.ToString());
        Assert.Contains("\r\nTEL;FAX:+12015550123\r\n", card.ToString(VCardVersion.V21), StringComparison.Ordinal);
        Assert.Equal("+12015550123", RoundTrip<MapiContact>(card.ToMapiContactBuilder()).BusinessFaxNumber);
    }

    [Fact]
    public void VCard_RepeatedLists_KeepTheirParameters()
    {
        var text = FormatCard(VCardVersion.V40, "FN:Ann", "NICKNAME;LANGUAGE=en:Annie,A\\,B", "item1.NICKNAME;LANGUAGE=fr:Nanou", "CATEGORIES;LANGUAGE=en:Work", "item2.CATEGORIES;LANGUAGE=fr:Travail,Famille");
        var card = VCard.Parse(text).Single();
        Assert.Equal(["Annie", "A,B", "Nanou"], card.Nicknames);
        Assert.Equal(["Work", "Travail", "Famille"], card.Categories);
        Assert.Equal(text, card.ToString());

        // The new list does not have the language of one of the lines
        card.Categories.Add("New");
        Assert.Contains("\r\nCATEGORIES:Work,Travail,Famille,New\r\n", card.ToString(), StringComparison.Ordinal);

        // A single line keeps its parameters, as the other properties
        card = VCard.Parse(FormatCard(VCardVersion.V40, "FN:Ann", "CATEGORIES;LANGUAGE=en:Work")).Single();
        card.Categories.Add("Family");
        Assert.Contains("\r\nCATEGORIES;LANGUAGE=en:Work,Family\r\n", card.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void VCard_21_LineBreaksAndLongValues()
    {
        var card = new VCard { FormattedName = "Ann", Note = "line 1\nline 2" };
        const string Url = "https://example.com/a/very/long/address/that/does/not/fit/on/a/single/line/of/75/bytes";
        card.Urls.Add(new VCardValue(Url));
        card.Photo = new byte[100];
        var text = card.ToString(VCardVersion.V21);
        Assert.Contains("\r\nNOTE;ENCODING=QUOTED-PRINTABLE:line=201=0D=0Aline=202\r\n", text, StringComparison.Ordinal);
        Assert.Contains("\r\nURL;ENCODING=QUOTED-PRINTABLE:https://example.com/a/very/long/address/that/=\r\ndoes/not/fit", text, StringComparison.Ordinal);
        Assert.All(text.Split("\r\n"), line => Assert.HasCountLessThanOrEqual(76, line));
        var copy = VCard.Parse(text).Single();
        Assert.Equal("line 1\nline 2", copy.Note);
        Assert.Equal(Url, copy.Urls.Single().Value);
        Assert.Equal(new byte[100], copy.Photo!.Value.ToArray());
    }

    [Fact]
    public void VCard_21_FoldedLines()
    {
        // vCard 2.1 folds the lines before a white space of the text (RFC 822), which is part of the value
        var card = VCard.Parse(FormatCard(VCardVersion.V21, "FN:Ann", "NOTE:one two\r\n three\r\n\tfour", "TITLE;ENCODING=QUOTED-PRINTABLE:Caf=C3=A9=\r\n au lait", "PHOTO;ENCODING=BASE64;TYPE=PNG:AAEC\r\n  AwQF\r\n", "KEY;BASE64:AAEC\r\n AwQF")).Single();
        Assert.Equal("one two three\tfour", card.Note);
        Assert.Equal("Café au lait", card.Title);
        Assert.Equal([0, 1, 2, 3, 4, 5], card.Photo!.Value.ToArray());
        Assert.Equal("AAECAwQF", card.OtherProperties.Single().Value);

        // The next versions remove it
        Assert.Equal("one twothree", VCard.Parse(FormatCard(VCardVersion.V30, "FN:Ann", "NOTE:one two\r\n three")).Single().Note);
    }

    private static IEnumerable<T> FindItems<T>(PstFolder folder)
        where T : MapiMessage
    {
        foreach (var item in folder.EnumerateItems().OfType<T>())
        {
            yield return item;
        }

        foreach (var child in folder.Folders)
        {
            foreach (var item in FindItems<T>(child))
            {
                yield return item;
            }
        }
    }

    private static string Describe(VCard card) => string.Join(" | ",
        card.FormattedName,
        card.FamilyName,
        card.GivenName,
        string.Join(",", card.Emails.Select(email => email.Value)),
        string.Join(",", card.Phones.Select(phone => phone.Value.StartsWith("tel:", StringComparison.Ordinal) ? phone.Value[4..] : phone.Value)),
        card.Organization,
        string.Join(",", card.OrganizationUnits),
        card.Title,
        card.Note,
        card.Birthday?.ToString("O", CultureInfo.InvariantCulture),
        string.Join(",", card.Categories),
        string.Join(",", card.Nicknames),
        string.Join(";", card.Addresses.Select(address => address.Street + "/" + address.Locality + "/" + address.PostalCode + "/" + address.Country)));
}
